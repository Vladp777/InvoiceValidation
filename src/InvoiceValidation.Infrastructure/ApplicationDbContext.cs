using InvoiceValidation.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace InvoiceValidation.Infrastructure;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityUserContext<AppUser, Guid>(options)
{
    public DbSet<Scope> Scopes => Set<Scope>();
    public DbSet<UserScopeRole> UserScopeRoles => Set<UserScopeRole>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<InvoiceVersion> InvoiceVersions => Set<InvoiceVersion>();
    public DbSet<RuleProfile> RuleProfiles => Set<RuleProfile>();
    public DbSet<ProcessingJob> ProcessingJobs => Set<ProcessingJob>();
    public DbSet<ValidationRun> ValidationRuns => Set<ValidationRun>();
    public DbSet<ValidationResult> ValidationResults => Set<ValidationResult>();
    public DbSet<DuplicateCandidate> DuplicateCandidates => Set<DuplicateCandidate>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        ModelConfiguration.ConfigureAccess(model);
        ModelConfiguration.ConfigureDocuments(model);
        ModelConfiguration.ConfigureProcessing(model);
        ModelConfiguration.ConfigureValidation(model);
    }

    // The graph used to evaluate decisions must include both current document pointers.
    public IQueryable<ValidationRun> RunsForScope(Guid scopeId) => ValidationRuns
        .Where(r => r.Version.Document.ScopeId == scopeId)
        .Include(r => r.Version).ThenInclude(v => v.Document)
        .Include(r => r.Profile)
        .Include(r => r.Results)
        .Include(r => r.Candidates).ThenInclude(c => c.OtherVersion).ThenInclude(v => v.Document)
        .AsSplitQuery();

    public IQueryable<Document> DocumentsForScope(Guid scopeId) => Documents
        .Where(d => d.ScopeId == scopeId)
        .Include(d => d.Versions)
        .AsSplitQuery();
}
