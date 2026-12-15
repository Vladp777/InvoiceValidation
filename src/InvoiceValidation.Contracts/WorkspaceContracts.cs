namespace InvoiceValidation.Contracts;

public sealed record InvoiceRow(Guid Id, string Name, DateTimeOffset CreatedAt, string? Number, string? Supplier,
    DateOnly? Date, decimal? Gross, string? Currency, Guid? JobId, string? JobState, string? Status);
public sealed record InvoicePage(InvoiceRow[] Items, int Total)
{
    public const int PageSize = 50;
}
public sealed record VersionDto(Guid Id, int Number, DateTimeOffset CreatedAt, string Source, Guid? Author,
    InvoiceForm Invoice, FieldDto[] Fields, SuggestionDto[] Suggestions);
public sealed record SuggestionDto(string Path, string Raw, decimal Value, decimal Score, string Reason);
public sealed record FieldDto(string Path, string State, string? Raw, decimal? Confidence);
public sealed record JobEventDto(Guid Id, string State, int Attempt, DateTimeOffset CreatedAt, string? ErrorCode);
public sealed record HistoryDto(VersionDto[] Versions, JobEventDto[] Jobs);
public sealed record CorrectionDto(Guid ExpectedVersionId, InvoiceForm Invoice);
public sealed class InvoiceForm
{
    public InvoiceForm CreateDraft(IEnumerable<SuggestionDto> suggestions)
    {
        var draft = (InvoiceForm)MemberwiseClone();
        draft.Lines = Lines.Select(x => x.Copy()).ToList();
        draft.TaxGroups = TaxGroups.Select(x => x.Copy()).ToList();
        foreach (var suggestion in suggestions)
        {
            switch (suggestion.Path)
            {
                case "Net": draft.Net ??= suggestion.Value; break;
                case "Tax": draft.Tax ??= suggestion.Value; break;
                case "Gross": draft.Gross ??= suggestion.Value; break;
            }
        }
        return draft;
    }
    public string? InvoiceNumber { get; set; }
    public DateOnly? InvoiceDate { get; set; }
    public string? DocumentType { get; set; }
    public DateOnly? ServiceFrom { get; set; }
    public DateOnly? ServiceTo { get; set; }
    public string? SupplierName { get; set; }
    public string? SupplierTaxId { get; set; }
    public bool ConfirmSupplierTaxId { get; set; }
    public string? SupplierAddress { get; set; }
    public string? BuyerName { get; set; }
    public string? BuyerTaxId { get; set; }
    public string? BuyerAddress { get; set; }
    public string? Currency { get; set; }
    public decimal? Net { get; set; }
    public decimal? Tax { get; set; }
    public decimal? Gross { get; set; }
    public decimal? Payable { get; set; }
    public decimal? Prepaid { get; set; }
    public decimal? Rounding { get; set; }
    public decimal? Allowance { get; set; }
    public decimal? Charge { get; set; }
    public bool LinesComplete { get; set; }
    public bool TaxGroupsComplete { get; set; }
    public bool AdjustmentsComplete { get; set; }
    public bool AllocationComplete { get; set; }
    public List<LineForm> Lines { get; set; } = [];
    public List<GroupForm> TaxGroups { get; set; } = [];
}

public sealed class LineForm
{
    internal LineForm Copy() => (LineForm)MemberwiseClone();
    public int LineNo { get; set; }
    public string? Description { get; set; }
    public decimal? Quantity { get; set; }
    public decimal? Price { get; set; }
    public decimal? PriceBaseQty { get; set; }
    public decimal? Allowance { get; set; }
    public decimal? Charge { get; set; }
    public decimal? Net { get; set; }
    public decimal? Tax { get; set; }
    public decimal? RatePercent { get; set; }
    public string? Category { get; set; }
}

public sealed class GroupForm
{
    internal GroupForm Copy() => (GroupForm)MemberwiseClone();
    public string? Category { get; set; }
    public decimal? RatePercent { get; set; }
    public decimal? TaxableBase { get; set; }
    public decimal? Tax { get; set; }
    public decimal? AllocatedAllowance { get; set; }
    public decimal? AllocatedCharge { get; set; }
}
public sealed class ProfileForm
{
    public int Version { get; set; }
    public decimal AbsoluteTolerance { get; set; } = 0.01m;
    public decimal GrossTolerance { get; set; } = 0.01m;
    public decimal NumberThreshold { get; set; } = 0.85m;
    public decimal SupplierThreshold { get; set; } = 0.90m;
    public int DateToleranceDays { get; set; }
    public string RequiredFields { get; set; } = "InvoiceNumber, InvoiceDate, Currency, SupplierName, Gross";
    public bool IgnoreNumberCase { get; set; }
    public bool? NetPriceBeforeAdjustments { get; set; }
    public string RateCategories { get; set; } = "S, R";
}
public sealed record GrantDto(string UserName, string Role);
public sealed class AccountForm
{
    public string UserName { get; set; } = "";
    public string Role { get; set; } = "Operator";
    public string? Password { get; set; }
}
