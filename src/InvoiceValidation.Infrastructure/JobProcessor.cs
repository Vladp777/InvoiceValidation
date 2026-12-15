using System.Text.Json;
using InvoiceValidation.Application;
using InvoiceValidation.Domain.Duplicates;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using InvoiceValidation.Domain.Validation;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace InvoiceValidation.Infrastructure;

public sealed class JobProcessor(ApplicationDbContext db, LocalOriginals files, IInvoiceRecognizer recognizer,
    DuplicateSearch duplicates) : IJobProcessor
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(3);
    private sealed record Claim(Guid Id, Guid Token, Guid ScopeId, Guid DocumentId, Guid? VersionId);

    private Task<DateTimeOffset> Now(CancellationToken ct) =>
        db.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);

    public async Task<bool> ProcessNextAsync(Guid scopeId, CancellationToken ct)
    {
        var claim = await Reserve(scopeId, ct);
        if (claim == null) return false;
        if (claim.Token == Guid.Empty) return true; // Last expired attempt was finalized.
        try
        {
            RecognitionResult? result = null;
            if (claim.VersionId == null)
            {
                var doc = await db.Documents.AsNoTracking().SingleAsync(
                    d => d.Id == claim.DocumentId && d.ScopeId == scopeId, ct);
                var original = await files.ReadAsync(doc, ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                result = await recognizer.RecognizeAsync(original, timeout.Token);
            }
            await FinalizeAsync(claim, result, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Leave the lease recoverable even when shutdown interrupts a commit.
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var (code, retry) = ex switch
            {
                InvalidDataException => ("InvalidOriginal", false),
                FileNotFoundException => ("OriginalMissing", false),
                IOException => ("StorageUnavailable", true),
                OperationCanceledException or TimeoutException => ("RecognitionTimeout", true),
                HttpRequestException => ("ProviderUnavailable", true),
                DbUpdateConcurrencyException => ("ConcurrentUpdate", true),
                NpgsqlException { IsTransient: true } or DbUpdateException { InnerException: NpgsqlException { IsTransient: true } }
                    => ("DatabaseUnavailable", true),
                DbUpdateException => ("ResultWriteFailed", false),
                _ => ("ProcessingFailed", false)
            };
            await FailAsync(claim, code, retry, ct);
        }
        return true;
    }

    private async Task<Claim?> Reserve(Guid scopeId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT j."Id" AS "Value" FROM "ProcessingJobs" j
            JOIN "Documents" d ON d."Id" = j."DocumentId"
            WHERE d."ScopeId" = {scopeId} AND (
                (j."State" = 'Queued' AND (j."NextAttemptAt" IS NULL OR j."NextAttemptAt" <= now()))
                OR (j."State" = 'Running' AND j."LeaseUntil" <= now()))
            ORDER BY COALESCE(j."NextAttemptAt", j."LeaseUntil", j."CreatedAt"), j."Id"
            LIMIT 1 FOR UPDATE OF j SKIP LOCKED
            """).ToListAsync(ct);
        if (ids.Count == 0) return null;

        var job = await db.ProcessingJobs.SingleAsync(j => j.Id == ids[0], ct);
        var now = await Now(ct);
        if (job.State == ProcessingJobStatus.Running)
        {
            job.RecoverExpiredLease(now);
            Audit(scopeId, job, "LeaseExpired");
        }
        var token = Guid.Empty;
        if (job.State == ProcessingJobStatus.Queued)
        {
            token = job.Claim(now, Lease);
            Audit(scopeId, job, "JobClaimed");
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(job.Id, token, scopeId, job.DocumentId, job.VersionId);
    }

    private async Task<ProcessingJob?> OwnedJob(Claim claim, CancellationToken ct)
    {
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM "ProcessingJobs"
            WHERE "Id" = {claim.Id} AND "State" = 'Running' AND "LeaseToken" = {claim.Token}
                AND "LeaseUntil" > clock_timestamp() FOR UPDATE
            """).ToListAsync(ct);
        return ids.Count == 0 ? null : await db.ProcessingJobs.SingleAsync(j => j.Id == claim.Id, ct);
    }

    private async Task FinalizeAsync(Claim claim, RecognitionResult? recognition, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Serialize publication within a scope so two simultaneous arrivals cannot miss each other.
        await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM "Scopes" WHERE "Id" = {claim.ScopeId} FOR NO KEY UPDATE
            """).ToListAsync(ct);
        var job = await OwnedJob(claim, ct);
        if (job == null) return;
        var doc = await db.DocumentsForScope(claim.ScopeId).SingleAsync(d => d.Id == job.DocumentId, ct);
        var profile = await db.RuleProfiles.SingleAsync(p => p.Id == job.ProfileId && p.ScopeId == claim.ScopeId, ct);

        if (doc.CurrentVersionId != job.VersionId)
        {
            job.Fail(claim.Token, await Now(ct), "StaleVersion");
            Audit(claim.ScopeId, job, "JobFailed");
        }
        else
        {
            var version = recognition == null ? doc.CurrentVersion! :
                doc.AppendVersion(null, recognition.Data, InvoiceVersionSource.Recognition, recognition.ModelConfig);
            if (recognition != null) await db.SaveChangesAsync(ct);

            var checks = FinancialValidator.Validate(version, profile);
            var search = await duplicates.SearchAsync(claim.ScopeId, version.Id, profile.Id, NumberMatchMode.Fuzzy, ct);
            var run = new ValidationRun(version, profile, search.SearchComplete, checks, search.Matches);
            db.ValidationRuns.Add(run);
            await db.SaveChangesAsync(ct);
            var now = await Now(ct);
            if (now >= job.LeaseUntil) return; // Disposing the transaction rolls back the version and run.
            job.Complete(claim.Token, now);
            Audit(claim.ScopeId, job, "JobSucceeded", run);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task FailAsync(Claim claim, string code, bool retry, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var job = await OwnedJob(claim, ct);
        if (job == null) return;
        var now = await Now(ct);
        if (now >= job.LeaseUntil) return;
        job.Fail(claim.Token, now, code, retry ? now.AddSeconds(5 * (1 << Math.Min(job.Attempt - 1, 6))) : null);
        Audit(claim.ScopeId, job, job.State == ProcessingJobStatus.Queued ? "RetryScheduled" : "JobFailed");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private void Audit(Guid scope, ProcessingJob job, string action, ValidationRun? run = null)
    {
        var payload = JsonSerializer.Serialize(new
        {
            JobId = job.Id, job.Attempt, job.ErrorCode, job.NextAttemptAt,
            State = job.State.ToString(), job.ProfileId, VersionId = run?.VersionId ?? job.VersionId, RunId = run?.Id
        });
        db.AuditEvents.Add(new AuditEvent(scope, action, payload) { DocumentId = job.DocumentId });
    }
}
