using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace InvoiceValidation.Infrastructure;

public sealed record RegisterRow(Guid Id, string Name, DateTimeOffset Created, string? Number,
    string? Supplier, DateOnly? Date, decimal? Gross, string? Currency, Guid? JobId,
    ProcessingJobStatus? State, ValidationStatus? Status);

public sealed class WorkspaceQueries(ApplicationDbContext db)
{
    public async Task<(RegisterRow[] Items, int Total)> SearchAsync(Guid scopeId, string? number,
        string? supplier, DateOnly? from, DateOnly? to, ProcessingJobStatus? state, int page, int pageSize, CancellationToken ct)
    {
        var rows = from doc in db.Documents.AsNoTracking()
                   where doc.ScopeId == scopeId
                   from v in db.InvoiceVersions.Where(v => v.Id == doc.CurrentVersionId && v.DocumentId == doc.Id).DefaultIfEmpty()
                   from j in db.ProcessingJobs.Where(j => j.DocumentId == doc.Id)
                       .OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).Take(1).DefaultIfEmpty()
                   select new { doc, v, j };
        if (!string.IsNullOrWhiteSpace(number))
            rows = rows.Where(r => r.v.Data.InvoiceNumber != null &&
                r.v.Data.InvoiceNumber.ToLower().Contains(number.Trim().ToLower()));
        if (!string.IsNullOrWhiteSpace(supplier))
            rows = rows.Where(r => r.v.Data.SupplierName != null &&
                r.v.Data.SupplierName.ToLower().Contains(supplier.Trim().ToLower()));
        if (from != null) rows = rows.Where(r => r.v.Data.InvoiceDate >= from);
        if (to != null) rows = rows.Where(r => r.v.Data.InvoiceDate <= to);
        if (state != null) rows = rows.Where(r => r.j.State == state);
        var count = await rows.CountAsync(ct);
        var items = await rows.OrderByDescending(r => r.doc.CreatedAt).ThenBy(r => r.doc.Id).Skip((page - 1) * pageSize)
            .Take(pageSize).Select(r => new RegisterRow(r.doc.Id, r.doc.OriginalName, r.doc.CreatedAt,
                r.v.Data.InvoiceNumber, r.v.Data.SupplierName, r.v.Data.InvoiceDate, r.v.Data.Gross,
                r.v.Data.Currency, (Guid?)r.j.Id, (ProcessingJobStatus?)r.j.State,
                db.ValidationRuns.Where(run => run.VersionId == r.doc.CurrentVersionId)
                    .OrderByDescending(run => run.CreatedAt).Select(run => (ValidationStatus?)run.InitialStatus).FirstOrDefault()))
            .ToArrayAsync(ct);
        // InitialStatus remains immutable. Decisions and version changes can alter the live status.
        var reviewIds = items.Where(i => i.Status == ValidationStatus.DuplicateReview).Select(i => i.Id).ToArray();
        if (reviewIds.Length != 0)
        {
            var runs = await db.RunsForScope(scopeId).AsNoTrackingWithIdentityResolution()
                .Where(r => reviewIds.Contains(r.Version.DocumentId) && r.VersionId == r.Version.Document.CurrentVersionId)
                .OrderByDescending(r => r.CreatedAt).ToListAsync(ct);
            for (var i = 0; i < items.Length; i++)
            {
                var id = items[i].Id;
                if (runs.FirstOrDefault(r => r.Version.DocumentId == id) is { } run)
                    items[i] = items[i] with { Status = run.Status };
            }
        }
        return (items, count);
    }

    public Task<Document?> DocumentAsync(Guid scope, Guid id, CancellationToken ct) =>
        db.DocumentsForScope(scope).AsNoTrackingWithIdentityResolution().SingleOrDefaultAsync(d => d.Id == id, ct);

    public Task<ProcessingJob[]> JobsAsync(Guid scope, Guid id, CancellationToken ct) =>
        db.ProcessingJobs.AsNoTracking().Where(j => j.DocumentId == id &&
            db.Documents.Any(d => d.Id == id && d.ScopeId == scope)).OrderByDescending(j => j.CreatedAt).ToArrayAsync(ct);
}
