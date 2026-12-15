using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Entities;

public sealed record DuplicateMatch(InvoiceVersion OtherVersion, string Evidence,
    int? NumberDistance = null, decimal? NumberSimilarity = null, decimal? SupplierSimilarity = null);

public sealed class DuplicateCandidate : BaseEntity
{
    private readonly ValidationRun _run;
    private DuplicateCandidate()
    {
        _run = null!;
        OtherVersion = null!;
        Evidence = null!;
    }
    public bool IsCurrent => _run.Version.Document.CurrentVersionId == _run.VersionId &&
        OtherVersion.Document.CurrentVersionId == OtherVersionId;
    public Guid RunId { get; }
    public InvoiceVersion OtherVersion { get; }
    public Guid OtherVersionId { get; }
    public string Evidence { get; }
    public int? NumberDistance { get; }
    public decimal? NumberSimilarity { get; }
    public decimal? SupplierSimilarity { get; }
    public DuplicateMatch Match => new(OtherVersion, Evidence, NumberDistance, NumberSimilarity, SupplierSimilarity);
    public DuplicateDecision Decision { get; private set; } = DuplicateDecision.Pending;
    public Guid? DecidedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    internal DuplicateCandidate(ValidationRun run, DuplicateMatch match)
    {
        var other = match.OtherVersion;
        if (other.DocumentId == run.Version.DocumentId || other.Document.ScopeId != run.Profile.ScopeId ||
            match.NumberDistance < 0 || match.NumberSimilarity is < 0 or > 1 ||
            match.SupplierSimilarity is < 0 or > 1)
            throw new ArgumentException("Invalid duplicate candidate.");
        RequireText(match.Evidence);
        _run = run;
        RunId = run.Id;
        OtherVersion = other;
        OtherVersionId = other.Id;
        Evidence = match.Evidence;
        NumberDistance = match.NumberDistance;
        NumberSimilarity = match.NumberSimilarity;
        SupplierSimilarity = match.SupplierSimilarity;
    }

    public void Decide(DuplicateDecision decision, Guid actor, DateTimeOffset now)
    {
        if (!IsCurrent || Decision != DuplicateDecision.Pending ||
            decision is not (DuplicateDecision.Confirmed or DuplicateDecision.Dismissed))
            throw new InvalidOperationException("Expected a pending candidate and a final decision.");
        DecidedBy = RequireId(actor);
        DecidedAt = now.ToUniversalTime();
        Decision = decision;
    }
}
