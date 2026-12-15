using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Entities;

public sealed class InvoiceVersion : BaseEntity
{
    public Document Document { get; }
    public Guid DocumentId { get; }
    public int VersionNo { get; }
    public InvoiceVersionSource Source { get; }
    public string ModelConfig { get; }
    public Guid? CreatedBy { get; }
    public InvoiceData Data { get; }

    private InvoiceVersion()
    {
        Document = null!;
        ModelConfig = null!;
        Data = null!;
    }

    internal InvoiceVersion(Document document, int versionNo, InvoiceData data,
        InvoiceVersionSource source, string modelConfig, Guid? createdBy)
    {
        ArgumentNullException.ThrowIfNull(data);
        Document = document;
        DocumentId = document.Id;
        VersionNo = versionNo;
        Source = source;
        ModelConfig = RequireText(modelConfig);
        CreatedBy = createdBy;
        Data = data.Snapshot(Id);
    }
}

public sealed record InvoiceData
{
    internal static readonly IReadOnlyDictionary<string, System.Reflection.PropertyInfo> ScalarFields =
        typeof(InvoiceData).GetProperties()
            .Where(p => p.PropertyType == typeof(string) || Nullable.GetUnderlyingType(p.PropertyType) != null)
            .ToDictionary(p => p.Name, StringComparer.Ordinal);

    public string? InvoiceNumber { get; init; }
    public DateOnly? InvoiceDate { get; init; }
    public DateOnly? ServiceFrom { get; init; }
    public DateOnly? ServiceTo { get; init; }
    public string? SupplierName { get; init; }
    public string? SupplierTaxId { get; init; }
    public string? SupplierAddress { get; init; }
    public string? BuyerName { get; init; }
    public string? BuyerTaxId { get; init; }
    public string? BuyerAddress { get; init; }
    public string? Currency { get; init; }
    public DocumentType? DocumentType { get; init; }
    public decimal? Net { get; init; }
    public decimal? Tax { get; init; }
    public decimal? Gross { get; init; }
    public decimal? Allowance { get; init; }
    public decimal? Charge { get; init; }
    public decimal? Prepaid { get; init; }
    public decimal? Payable { get; init; }
    public decimal? Rounding { get; init; }
    public bool LinesComplete { get; init; }
    public bool TaxGroupsComplete { get; init; }
    public bool AdjustmentsComplete { get; init; }
    public bool AllocationComplete { get; init; }
    private readonly List<InvoiceLine> _lines = [];
    public IReadOnlyList<InvoiceLine> Lines
    {
        get => _lines.AsReadOnly();
        init => _lines = [.. value];
    }
    private readonly List<TaxGroup> _taxGroups = [];
    public IReadOnlyList<TaxGroup> TaxGroups
    {
        get => _taxGroups.AsReadOnly();
        init => _taxGroups = [.. value];
    }
    private readonly List<ExtractedField> _fields = [];
    public IReadOnlyList<ExtractedField> Fields
    {
        get => _fields.AsReadOnly();
        init => _fields = [.. value];
    }

    internal InvoiceData Snapshot(Guid versionId)
    {
        if (Lines.Any(l => l.LineNo <= 0) || Lines.DistinctBy(l => l.LineNo).Count() != Lines.Count)
            throw new ArgumentException("Line numbers must be positive and unique.");
        foreach (var field in Fields)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(field.FieldPath);
            if (!Enum.IsDefined(field.State) || field.Confidence is < 0 or > 1 || field.Page is <= 0)
                throw new ArgumentException("Invalid recognition metadata.");
        }

        return this with
        {
            Lines = Lines.Select(l => l with { Id = Guid.NewGuid(), VersionId = versionId }).ToList(),
            TaxGroups = TaxGroups.Select(g => g with { Id = Guid.NewGuid(), VersionId = versionId }).ToList(),
            Fields = Fields.Select(f => f with { Id = Guid.NewGuid(), VersionId = versionId }).ToList()
        };
    }
}
