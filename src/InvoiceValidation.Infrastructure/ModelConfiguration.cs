using System.Text.Json;
using InvoiceValidation.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InvoiceValidation.Infrastructure;

internal static class ModelConfiguration
{
    private static EntityTypeBuilder<T> Entity<T>(ModelBuilder model) where T : BaseEntity
    {
        var entity = model.Entity<T>();
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Id).ValueGeneratedNever();
        entity.Property(x => x.CreatedAt);
        return entity;
    }

    public static void ConfigureAccess(ModelBuilder model)
    {
        model.Entity<AppUser>().Property(u => u.UserName).IsRequired();
        Entity<Scope>(model).Property(s => s.Name).IsRequired();
        var grant = model.Entity<UserScopeRole>();
        grant.HasKey(g => new { g.UserId, g.ScopeId, g.Role });
        grant.Property(g => g.Role).HasConversion<string>().HasMaxLength(30);
        grant.HasOne<Scope>().WithMany().HasForeignKey(g => g.ScopeId).OnDelete(DeleteBehavior.Restrict);
        grant.HasOne<AppUser>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Restrict);

        var audit = Entity<AuditEvent>(model);
        audit.Property(a => a.EventType);
        audit.Property(a => a.Payload).HasColumnType("jsonb");
        audit.HasOne<AppUser>().WithMany().HasForeignKey(a => a.ActorId).OnDelete(DeleteBehavior.Restrict);
        audit.HasOne<Scope>().WithMany().HasForeignKey(a => a.ScopeId).OnDelete(DeleteBehavior.Restrict);
        audit.HasOne<Document>().WithMany().HasForeignKey(a => a.DocumentId).OnDelete(DeleteBehavior.Restrict);
    }

    public static void ConfigureDocuments(ModelBuilder model)
    {
        var doc = Entity<Document>(model);
        doc.Ignore(d => d.CurrentVersion);
        doc.Property(d => d.CurrentVersionId).IsConcurrencyToken();
        doc.Property(d => d.IdempotencyKey);
        doc.Property(d => d.OriginalName);
        doc.Property(d => d.FileKey);
        doc.Property(d => d.FileSize);
        doc.Property(d => d.FileHash).HasMaxLength(64).IsFixedLength();
        doc.Property(d => d.MimeType).HasMaxLength(100);
        doc.HasOne<Scope>().WithMany().HasForeignKey(d => d.ScopeId).OnDelete(DeleteBehavior.Restrict);
        doc.HasOne<AppUser>().WithMany().HasForeignKey(d => d.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        doc.HasIndex(d => new { d.ScopeId, d.CreatedBy, d.IdempotencyKey }).IsUnique();
        doc.HasIndex(d => new { d.ScopeId, d.FileHash });

        var version = Entity<InvoiceVersion>(model);
        version.HasOne(v => v.Document).WithMany(d => d.Versions)
            .HasForeignKey(v => v.DocumentId).OnDelete(DeleteBehavior.Restrict);
        version.HasOne<AppUser>().WithMany().HasForeignKey(v => v.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        version.Property(v => v.VersionNo);
        version.Property(v => v.Source).HasConversion<string>().HasMaxLength(30);
        version.Property(v => v.ModelConfig);
        version.HasIndex(v => new { v.DocumentId, v.VersionNo }).IsUnique();
        version.HasAlternateKey(v => new { v.DocumentId, v.Id });
        version.OwnsOne(v => v.Data, data =>
        {
            data.Property(d => d.Currency).HasMaxLength(3).IsFixedLength();
            data.Property(d => d.DocumentType).HasConversion<string>().HasMaxLength(30);
            data.HasIndex(d => new { d.SupplierTaxId, d.Currency, d.InvoiceDate });
            data.OwnsMany(d => d.Lines, line =>
            {
                line.ToTable("InvoiceLines");
                line.WithOwner().HasForeignKey(l => l.VersionId);
                line.HasKey(l => l.Id);
                line.Property(l => l.Id).ValueGeneratedNever();
                line.HasIndex(l => new { l.VersionId, l.LineNo }).IsUnique();
                line.Property(l => l.Quantity).HasPrecision(18, 6);
                line.Property(l => l.Price).HasPrecision(18, 6);
                line.Property(l => l.PriceBaseQty).HasPrecision(18, 6);
                line.Property(l => l.TaxCategory).HasMaxLength(20);
                ConfigureRate(line.Property(l => l.TaxRate));
            });
            data.OwnsMany(d => d.TaxGroups, group =>
            {
                group.ToTable("TaxGroups");
                group.WithOwner().HasForeignKey(g => g.VersionId);
                group.HasKey(g => g.Id);
                group.Property(g => g.Id).ValueGeneratedNever();
                group.Property(g => g.Category).HasMaxLength(20);
                ConfigureRate(group.Property(g => g.Rate));
            });
            data.OwnsMany(d => d.Fields, field =>
            {
                field.ToTable("ExtractedFields");
                field.WithOwner().HasForeignKey(f => f.VersionId);
                field.HasKey(f => f.Id);
                field.Property(f => f.Id).ValueGeneratedNever();
                field.Property(f => f.Confidence).HasPrecision(6, 5);
                field.Property(f => f.State).HasConversion<string>().HasMaxLength(20);
                field.Property(f => f.Location).HasColumnType("jsonb");
            });
        });
        version.Navigation(v => v.Data).IsRequired();
        foreach (var type in new[] { typeof(InvoiceData), typeof(InvoiceLine), typeof(TaxGroup) })
        {
            foreach (var property in model.Model.FindEntityType(type)!.GetProperties())
            {
                if (property.ClrType != typeof(decimal?) || property.GetPrecision() != null) continue;
                property.SetPrecision(18);
                property.SetScale(4);
            }
        }
    }

    private static void ConfigureRate(PropertyBuilder<TaxRate?> rate) =>
        rate.HasConversion<decimal?>(
            value => value.HasValue ? value.Value.Fraction : null,
            value => value.HasValue ? new TaxRate(value.Value) : null).HasPrecision(9, 6);

    public static void ConfigureProcessing(ModelBuilder model)
    {
        var profile = Entity<RuleProfile>(model);
        profile.HasOne<Scope>().WithMany().HasForeignKey(p => p.ScopeId).OnDelete(DeleteBehavior.Restrict);
        profile.HasOne<AppUser>().WithMany().HasForeignKey(p => p.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        profile.Property(p => p.VersionNo);
        profile.HasIndex(p => new { p.ScopeId, p.VersionNo }).IsUnique();
        profile.Property(p => p.Config).HasColumnType("jsonb").HasConversion(
            config => JsonSerializer.Serialize(config, JsonSerializerOptions.Default),
            json => ReadConfig(json));

        var job = Entity<ProcessingJob>(model);
        job.Property(j => j.MaxAttempts);
        job.Property(j => j.State).HasConversion<string>().HasMaxLength(30);
        job.Property(j => j.ErrorCode).HasMaxLength(80);
        job.Property<uint>("xmin").IsRowVersion();
        job.HasIndex(j => new { j.State, j.NextAttemptAt });
        job.HasOne<Document>().WithMany().HasForeignKey(j => j.DocumentId).OnDelete(DeleteBehavior.Restrict);
        job.HasOne<RuleProfile>().WithMany().HasForeignKey(j => j.ProfileId).OnDelete(DeleteBehavior.Restrict);
        job.HasOne<InvoiceVersion>().WithMany()
            .HasForeignKey(j => new { j.DocumentId, j.VersionId })
            .HasPrincipalKey(v => new { v.DocumentId, v.Id }).OnDelete(DeleteBehavior.Restrict);
    }

    private static RuleConfiguration ReadConfig(string json)
    {
        var config = JsonSerializer.Deserialize<RuleConfiguration>(json) ?? throw new JsonException();
        return config with { RequiredFields = config.RequiredFields.ToList().AsReadOnly() };
    }

    public static void ConfigureValidation(ModelBuilder model)
    {
        var run = Entity<ValidationRun>(model);
        run.Property(r => r.InitialStatus).HasConversion<string>().HasMaxLength(30);
        run.Property(r => r.SearchComplete);
        run.HasOne(r => r.Version).WithMany().HasForeignKey(r => r.VersionId).OnDelete(DeleteBehavior.Restrict);
        run.HasOne(r => r.Profile).WithMany().HasForeignKey(r => r.ProfileId).OnDelete(DeleteBehavior.Restrict);
        run.HasIndex(r => new { r.VersionId, r.CreatedAt });

        var result = Entity<ValidationResult>(model);
        result.HasOne<ValidationRun>().WithMany(r => r.Results).HasForeignKey(r => r.RunId).OnDelete(DeleteBehavior.Restrict);
        result.OwnsOne(r => r.Check, check =>
        {
            check.Property(c => c.RuleCode).HasMaxLength(40);
            check.Property(c => c.Outcome).HasConversion<string>().HasMaxLength(20);
            check.Property(c => c.Severity).HasConversion<string>().HasMaxLength(20);
            check.Property(c => c.Actual).HasPrecision(18, 6);
            check.Property(c => c.Expected).HasPrecision(18, 6);
            check.Property(c => c.Tolerance).HasPrecision(18, 6);
        });
        result.Navigation(r => r.Check).IsRequired();

        var candidate = Entity<DuplicateCandidate>(model);
        candidate.Ignore(c => c.Match);
        candidate.HasOne<ValidationRun>("_run").WithMany(r => r.Candidates)
            .HasForeignKey(c => c.RunId).OnDelete(DeleteBehavior.Restrict);
        candidate.HasOne(c => c.OtherVersion).WithMany().HasForeignKey(c => c.OtherVersionId).OnDelete(DeleteBehavior.Restrict);
        candidate.HasOne<AppUser>().WithMany().HasForeignKey(c => c.DecidedBy).OnDelete(DeleteBehavior.Restrict);
        candidate.HasIndex(c => new { c.RunId, c.OtherVersionId }).IsUnique();
        candidate.Property(c => c.Decision).HasConversion<string>().HasMaxLength(20).IsConcurrencyToken();
        candidate.Property(c => c.Evidence).HasColumnType("jsonb");
        candidate.Property(c => c.NumberDistance);
        candidate.Property(c => c.NumberSimilarity).HasPrecision(8, 7);
        candidate.Property(c => c.SupplierSimilarity).HasPrecision(8, 7);
    }
}
