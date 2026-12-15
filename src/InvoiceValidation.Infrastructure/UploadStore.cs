using System.Text.Json;
using InvoiceValidation.Application;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace InvoiceValidation.Infrastructure;

public sealed class UploadStore(ApplicationDbContext db, LocalOriginals originals) : IUploadStore
{
    private IQueryable<Document> Readable(Guid actor, Guid scope) =>
        db.Documents.AsNoTracking().Where(d => d.ScopeId == scope &&
            db.UserScopeRoles.Any(g => g.UserId == actor && g.ScopeId == scope &&
                (g.Role == UserRole.Controller || g.Role == UserRole.Operator)) &&
            db.Users.Any(u => u.Id == actor && u.Active));

    public Task<JobDetails?> JobAsync(Guid actor, Guid scopeId, Guid jobId, CancellationToken ct) =>
        (from job in db.ProcessingJobs
         join doc in Readable(actor, scopeId) on job.DocumentId equals doc.Id
         where job.Id == jobId
         select new JobDetails(job.Id, job.DocumentId, job.ProfileId, job.State, job.Attempt,
             job.MaxAttempts, job.CreatedAt, job.FinishedAt, job.ErrorCode)).SingleOrDefaultAsync(ct);

    public async Task<Original?> OriginalAsync(Guid actor, Guid scopeId, Guid documentId, CancellationToken ct)
    {
        var doc = await Readable(actor, scopeId).SingleOrDefaultAsync(d => d.Id == documentId, ct);
        return doc == null ? null : await originals.ReadAsync(doc, ct);
    }

    private async Task<UploadResult?> Replay(Guid actor, UploadDocument command, string hash, CancellationToken ct)
    {
        var existing = await (from doc in Readable(actor, command.ScopeId)
                              join job in db.ProcessingJobs on doc.Id equals job.DocumentId
                              where doc.CreatedBy == actor && doc.IdempotencyKey == command.Key && job.VersionId == null
                              orderby job.CreatedAt, job.Id
                              select new { doc.FileHash, job.DocumentId, job.Id }).FirstOrDefaultAsync(ct);
        if (existing == null) return null;
        return existing.FileHash == hash
            ? new(UploadError.None, new(existing.DocumentId, existing.Id))
            : new(UploadError.KeyConflict);
    }

    public async Task<UploadResult> RegisterAsync(Guid actor, UploadDocument command, string hash, CancellationToken ct)
    {
        var replay = await Replay(actor, command, hash, ct);
        if (replay != null) return replay;

        var profile = await db.RuleProfiles.Where(p => p.ScopeId == command.ScopeId)
            .OrderByDescending(p => p.VersionNo).FirstOrDefaultAsync(ct);
        if (profile == null) return new(UploadError.MissingProfile);

        var doc = new Document(command.ScopeId, actor, command.Key, Guid.NewGuid().ToString("N"),
            command.Name, command.MimeType, command.Content.Length, hash);
        var job = new ProcessingJob(doc, profile, 3);
        var audit = new AuditEvent(command.ScopeId, "DocumentUploaded",
            JsonSerializer.Serialize(new { JobId = job.Id, job.ProfileId }))
            { DocumentId = doc.Id, ActorId = actor };

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var grants = await db.Database.SqlQuery<Guid>($"""
            SELECT g."UserId" AS "Value" FROM "UserScopeRoles" g
            JOIN "AspNetUsers" u ON u."Id" = g."UserId"
            WHERE g."UserId" = {actor} AND g."ScopeId" = {command.ScopeId}
                AND g."Role" IN ('Operator', 'Controller') AND u."Active" FOR SHARE OF g, u
            """).ToListAsync(ct);
        if (grants.Count == 0) return new(UploadError.Forbidden);

        db.AddRange(doc, job, audit);
        try
        {
            // Reserve the unique operation before writing any bytes to permanent storage.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Documents_ScopeId_CreatedBy_IdempotencyKey" })
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            return await Replay(actor, command, hash, ct) ?? throw new InvalidOperationException("Upload replay unavailable.");
        }

        try
        {
            await originals.WriteAsync(doc.FileKey, command.Content, ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            return new(UploadError.StorageUnavailable);
        }
        // Do not delete a completed file on an ambiguous commit failure.
        await transaction.CommitAsync(CancellationToken.None);
        return new(UploadError.None, new(doc.Id, job.Id));
    }
}
