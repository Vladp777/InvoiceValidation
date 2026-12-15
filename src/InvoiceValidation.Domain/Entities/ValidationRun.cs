using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Entities;

// A run records completed checks. ProcessingJob tracks technical failures.
public sealed class ValidationRun : BaseEntity
{
    public InvoiceVersion Version { get; }
    public Guid VersionId { get; }
    public RuleProfile Profile { get; }
    public Guid ProfileId { get; }
    public bool SearchComplete { get; }
    private readonly List<ValidationResult> _results = [];
    public IReadOnlyList<ValidationResult> Results => _results.AsReadOnly();
    private readonly List<DuplicateCandidate> _candidates = [];
    public IReadOnlyList<DuplicateCandidate> Candidates => _candidates.AsReadOnly();

    private ValidationRun()
    {
        Version = null!;
        Profile = null!;
    }

    public ValidationRun(InvoiceVersion version, RuleProfile profile, bool searchComplete,
        IEnumerable<RuleCheck> checks, IEnumerable<DuplicateMatch> matches)
    {
        if (version.Document.ScopeId != profile.ScopeId)
            throw new ArgumentException("Profile belongs to another scope.");
        Version = version;
        VersionId = version.Id;
        ProfileId = profile.Id;
        Profile = profile;
        SearchComplete = searchComplete;
        _results = checks.Select(check => new ValidationResult(Id, check)).ToList();
        _candidates = matches.Select(match => new DuplicateCandidate(this, match)).ToList();
        if (Results.DistinctBy(r => (r.Check.RuleCode, r.Check.FieldPath)).Count() != Results.Count ||
            Candidates.DistinctBy(c => c.OtherVersionId).Count() != Candidates.Count)
            throw new ArgumentException("Duplicate result or candidate in a single run.");
        InitialStatus = Status;
    }

    public ValidationStatus InitialStatus { get; }

    public ValidationStatus Status
    {
        get
        {
            var checks = Results.Select(r => r.Check);
            if (checks.Any(c => c is { Outcome: RuleOutcome.Fail, Severity: ValidationSeverity.Error }))
                return ValidationStatus.NeedsCorrection;
            if (checks.All(c => c.Outcome == RuleOutcome.NotApplicable) ||
                checks.Any(c => c.IsRequired && c.Outcome == RuleOutcome.Unknown))
                return ValidationStatus.InsufficientData;
            if (Candidates.Any(c => c.IsCurrent && c.Decision != DuplicateDecision.Dismissed))
                return ValidationStatus.DuplicateReview;
            if (!SearchComplete || Candidates.Any(c => !c.IsCurrent) ||
                checks.Any(c => c.Outcome is RuleOutcome.Fail or RuleOutcome.Unknown))
                return ValidationStatus.Warnings;
            return ValidationStatus.Passed;
        }
    }
}

public sealed record RuleCheck(string RuleCode, string FieldPath, RuleOutcome Outcome,
    ValidationSeverity Severity, string Message, bool IsRequired = true)
{
    public decimal? Actual { get; init; }
    public decimal? Expected { get; init; }
    public decimal? Tolerance { get; init; }
    public decimal? Delta => Actual is decimal actual && Expected is decimal expected ? Math.Abs(actual - expected) : null;
    public decimal? RelativeDeviationPercent => Expected is null or 0 ? null : Delta / Math.Abs(Expected.Value) * 100m;
}

public sealed class ValidationResult : BaseEntity
{
    public Guid RunId { get; }
    public RuleCheck Check { get; }

    private ValidationResult() => Check = null!;

    internal ValidationResult(Guid runId, RuleCheck check)
    {
        RequireText(check.RuleCode);
        RequireText(check.FieldPath);
        RequireText(check.Message);
        if (check.Tolerance < 0 || !Enum.IsDefined(check.Outcome) || !Enum.IsDefined(check.Severity))
            throw new ArgumentException("Invalid rule result.");
        RunId = runId;
        Check = check;
    }
}
