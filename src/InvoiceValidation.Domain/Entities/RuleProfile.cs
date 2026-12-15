using System.Collections.Immutable;
using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Entities;

public sealed record RulePolicy(bool Required = true, ValidationSeverity Severity = ValidationSeverity.Error,
    decimal? Tolerance = null, bool Applicable = true);

public sealed record RuleConfiguration(
    decimal AbsoluteTolerance,
    decimal RelativeTolerancePercent,
    decimal NumberSimilarityThreshold,
    decimal SupplierSimilarityThreshold,
    int DateToleranceDays,
    decimal GrossTolerance,
    IReadOnlyList<string> RequiredFields)
{
    public bool IgnoreInvoiceNumberCase { get; init; }
    public int DecimalPlaces { get; init; } = 2;
    public MidpointRounding RoundingMode { get; init; } = MidpointRounding.AwayFromZero;

    // true = net price before adjustments, false = formula does not apply, null = unknown.
    public bool? NetPriceBeforeAdjustments { get; init; }
    public ImmutableDictionary<string, bool> TaxByRate { get; init; } = ImmutableDictionary<string, bool>.Empty;
    public ImmutableDictionary<string, RulePolicy> Rules { get; init; } = ImmutableDictionary<string, RulePolicy>.Empty;
    public ImmutableDictionary<DocumentType, ImmutableArray<string>> AdditionalRequiredFields { get; init; }
        = ImmutableDictionary<DocumentType, ImmutableArray<string>>.Empty;

    internal RuleConfiguration Snapshot()
    {
        if (AbsoluteTolerance < 0 || RelativeTolerancePercent < 0 || GrossTolerance < 0 ||
            DateToleranceDays < 0 || NumberSimilarityThreshold is < 0 or > 1 ||
            SupplierSimilarityThreshold is < 0 or > 1 || DecimalPlaces is < 0 or > 28 ||
            !Enum.IsDefined(RoundingMode) || RequiredFields is null || RequiredFields.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Invalid rule configuration.");
        if (Rules is null || TaxByRate is null || AdditionalRequiredFields is null ||
            Rules.Any(r => !Enumerable.Range(1, 11).Any(i => r.Key == $"MR-{i:00}") ||
                r.Value is null || r.Value.Tolerance < 0 || !Enum.IsDefined(r.Value.Severity)) ||
            TaxByRate.Keys.Any(string.IsNullOrWhiteSpace) ||
            AdditionalRequiredFields.Any(p => !Enum.IsDefined(p.Key) || p.Value.IsDefault ||
                p.Value.Any(string.IsNullOrWhiteSpace)))
            throw new ArgumentException("Invalid financial rule settings.");
        foreach (var path in RequiredFields.Concat(AdditionalRequiredFields.Values.SelectMany(fields => fields)))
            if (!InvoiceData.ScalarFields.ContainsKey(path))
                throw new ArgumentException($"Unsupported required invoice field: {path}");
        return this with { RequiredFields = RequiredFields.Distinct().ToList().AsReadOnly() };
    }
}

public sealed class RuleProfile : BaseEntity
{
    public Guid ScopeId { get; }
    public Guid CreatedBy { get; }
    public int VersionNo { get; }
    public RuleConfiguration Config { get; }

    private RuleProfile() => Config = null!;

    public RuleProfile(Guid scopeId, Guid createdBy, RuleConfiguration config)
        : this(scopeId, createdBy, config, 1) { }

    private RuleProfile(Guid scopeId, Guid createdBy, RuleConfiguration config, int versionNo)
    {
        ArgumentNullException.ThrowIfNull(config);
        ScopeId = RequireId(scopeId);
        CreatedBy = RequireId(createdBy);
        VersionNo = versionNo;
        Config = config.Snapshot();
    }

    public RuleProfile Revise(Guid author, RuleConfiguration config) =>
        new(ScopeId, author, config, checked(VersionNo + 1));
}
