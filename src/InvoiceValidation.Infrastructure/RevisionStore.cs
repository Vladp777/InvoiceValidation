using System.Text.Json;
using InvoiceValidation.Application;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace InvoiceValidation.Infrastructure;

public sealed class RevisionStore(ApplicationDbContext db, ScopeAccess access) : IRevisionStore
{
    private async Task<bool> Lock(Guid scope, Guid document, CancellationToken ct)
    {
        var locked = await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM "Documents"
            WHERE "Id" = {document} AND "ScopeId" = {scope} FOR UPDATE
            """).ToListAsync(ct);
        return locked.Count != 0;
    }

    public async Task<JobAction> ChangeAsync(Guid actor, Guid scope, ChangeInvoice command, CancellationToken ct)
    {
        if (!await access.AllowsAsync(actor, scope, Permission.Correct, ct)) return new(OperationStatus.Forbidden);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Lock(scope, command.DocumentId, ct)) return new(OperationStatus.NotFound);
        var doc = await db.DocumentsForScope(scope).SingleAsync(d => d.Id == command.DocumentId, ct);
        if (doc.CurrentVersion is not { } previous || previous.Id != command.ExpectedVersionId)
            return new(OperationStatus.Conflict);
        var profile = await db.RuleProfiles.Where(p => p.ScopeId == scope)
            .OrderByDescending(p => p.VersionNo).FirstOrDefaultAsync(ct);
        if (profile == null) return new(OperationStatus.Conflict);
        var data = Revision.Apply(previous.Data, command.Data, command.ConfirmSupplierId);
        var version = doc.AppendVersion(previous.Id, data, InvoiceVersionSource.ManualCorrection,
            previous.ModelConfig, actor);
        var job = new ProcessingJob(doc, profile, 3, version);
        db.AddRange(job, new AuditEvent(scope, "InvoiceCorrected", JsonSerializer.Serialize(new
        {
            PreviousId = previous.Id, VersionId = version.Id, JobId = job.Id, job.ProfileId
        })) { DocumentId = doc.Id, ActorId = actor });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(OperationStatus.Success, job.Id);
    }

    public async Task<JobAction> RetryAsync(Guid actor, Guid scope, Guid jobId, CancellationToken ct)
    {
        if (!await access.AllowsAsync(actor, scope, Permission.RetryProcessing, ct))
            return new(OperationStatus.Forbidden);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var doc = await db.Documents.Where(d => d.ScopeId == scope &&
            db.ProcessingJobs.Any(j => j.DocumentId == d.Id && j.Id == jobId)).SingleOrDefaultAsync(ct);
        if (doc == null || !await Lock(scope, doc.Id, ct)) return new(OperationStatus.NotFound);
        await db.Entry(doc).ReloadAsync(ct);
        var latest = await db.ProcessingJobs.Where(j => j.DocumentId == doc.Id)
            .OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).FirstAsync(ct);
        if (latest.Id != jobId || latest.State != ProcessingJobStatus.Failed || latest.VersionId != doc.CurrentVersionId)
            return new(OperationStatus.Conflict);
        var version = latest.VersionId is null ? null : await db.InvoiceVersions.AsSplitQuery()
            .SingleAsync(v => v.Id == latest.VersionId && v.DocumentId == doc.Id, ct);
        var profile = await db.RuleProfiles.SingleAsync(p => p.Id == latest.ProfileId && p.ScopeId == scope, ct);
        var retry = new ProcessingJob(doc, profile, latest.MaxAttempts, version);
        db.AddRange(retry, new AuditEvent(scope, "ProcessingRetried",
            JsonSerializer.Serialize(new { PreviousJobId = jobId, JobId = retry.Id }))
            { DocumentId = doc.Id, ActorId = actor });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(OperationStatus.Success, retry.Id);
    }
}

