using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Entities;

public sealed class ProcessingJob : BaseEntity
{
    public Guid DocumentId { get; }
    public Guid ProfileId { get; }
    public Guid? VersionId { get; }
    public JobType JobType => VersionId.HasValue ? JobType.Revalidation : JobType.Recognition;
    public ProcessingJobStatus State { get; private set; } = ProcessingJobStatus.Queued;
    public int Attempt { get; private set; }
    public int MaxAttempts { get; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public DateTimeOffset? LeaseUntil { get; private set; }
    public Guid? LeaseToken { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string? ErrorCode { get; private set; }

    private ProcessingJob() { }

    public ProcessingJob(Document document, RuleProfile profile, int maxAttempts, InvoiceVersion? version = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);
        if (profile.ScopeId != document.ScopeId || (version != null && version.DocumentId != document.Id))
            throw new ArgumentException("Job document, version and profile must agree.");
        DocumentId = document.Id;
        ProfileId = profile.Id;
        VersionId = version?.Id;
        MaxAttempts = maxAttempts;
    }

    public Guid Claim(DateTimeOffset now, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration));
        if (NextAttemptAt > now || Attempt >= MaxAttempts)
            throw new InvalidOperationException("Job is not due or has no remaining attempts.");
        var until = now.ToUniversalTime().Add(duration);
        Transition(ProcessingJobStatus.Running);
        Attempt++;
        NextAttemptAt = null;
        ErrorCode = null;
        LeaseUntil = until;
        LeaseToken = Guid.NewGuid();
        return LeaseToken.Value;
    }

    public void Complete(Guid token, DateTimeOffset now)
    {
        EnsureOwner(token, now);
        FinishAttempt(ProcessingJobStatus.Succeeded, now);
    }

    public void Fail(Guid token, DateTimeOffset now, string errorCode, DateTimeOffset? retryAt = null)
    {
        EnsureOwner(token, now);
        if (retryAt < now)
            throw new ArgumentOutOfRangeException(nameof(retryAt));
        RecordFailure(now, RequireText(errorCode), retryAt);
    }

    public void RecoverExpiredLease(DateTimeOffset now)
    {
        if (State != ProcessingJobStatus.Running || LeaseUntil is null || LeaseUntil > now)
            throw new InvalidOperationException("No expired lease.");
        RecordFailure(now, "LeaseExpired", now);
    }

    private void RecordFailure(DateTimeOffset now, string code, DateTimeOffset? retryAt)
    {
        var retry = retryAt.HasValue && Attempt < MaxAttempts;
        FinishAttempt(retry ? ProcessingJobStatus.Queued : ProcessingJobStatus.Failed, now);
        ErrorCode = code;
        NextAttemptAt = retry ? retryAt?.ToUniversalTime() : null;
    }

    private void EnsureOwner(Guid token, DateTimeOffset now)
    {
        if (LeaseToken != token || LeaseUntil is null || LeaseUntil <= now)
            throw new InvalidOperationException("Missing or expired ownership.");
    }

    private void FinishAttempt(ProcessingJobStatus state, DateTimeOffset now)
    {
        Transition(state);
        LeaseToken = null;
        LeaseUntil = null;
        FinishedAt = state == ProcessingJobStatus.Queued ? null : now.ToUniversalTime();
    }

    private void Transition(ProcessingJobStatus next)
    {
        if (!ProcessingJobTransitions.Allows(State, next))
            throw new InvalidOperationException("Invalid job transition.");
        State = next;
    }
}
