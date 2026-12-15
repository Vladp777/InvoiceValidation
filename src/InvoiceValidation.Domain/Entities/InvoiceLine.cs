using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Entities;

public readonly record struct TaxRate
{
    public decimal Fraction { get; }

    public TaxRate(decimal fraction)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fraction, 1m);
        Fraction = fraction;
    }

    public static TaxRate FromPercent(decimal percent) => new(percent / 100m);
}

public abstract record VersionItem
{
    public Guid Id { get; internal init; }
    public Guid VersionId { get; internal init; }
}

public sealed record InvoiceLine(int LineNo) : VersionItem
{
    public string? Description { get; init; }
    public decimal? Quantity { get; init; }
    public decimal? Price { get; init; }
    public decimal? PriceBaseQty { get; init; }
    public decimal? Allowance { get; init; }
    public decimal? Charge { get; init; }
    public decimal? Net { get; init; }
    public decimal? Tax { get; init; }
    public TaxRate? TaxRate { get; init; }
    public string? TaxCategory { get; init; }
}

public sealed record TaxGroup : VersionItem
{
    public string? Category { get; init; }
    public TaxRate? Rate { get; init; }
    public decimal? TaxableBase { get; init; }
    public decimal? Tax { get; init; }
    public decimal? AllocatedAllowance { get; init; }
    public decimal? AllocatedCharge { get; init; }
}

public sealed record ExtractedField(string FieldPath, FieldState State) : VersionItem
{
    public string? RawValue { get; init; }
    public decimal? Confidence { get; init; }
    public int? Page { get; init; }
    public string? Location { get; init; }
}
