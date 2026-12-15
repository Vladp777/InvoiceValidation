using InvoiceValidation.Contracts;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Api;

internal static class InvoiceMapping
{
    public static InvoiceForm ToForm(this InvoiceData x) => new()
    {
        InvoiceNumber = x.InvoiceNumber,
        InvoiceDate = x.InvoiceDate,
        ServiceFrom = x.ServiceFrom,
        ServiceTo = x.ServiceTo,
        SupplierName = x.SupplierName,
        SupplierTaxId = x.SupplierTaxId,
        SupplierAddress = x.SupplierAddress,
        BuyerName = x.BuyerName,
        BuyerTaxId = x.BuyerTaxId,
        BuyerAddress = x.BuyerAddress,
        Currency = x.Currency,
        Net = x.Net,
        Tax = x.Tax,
        Gross = x.Gross,
        Payable = x.Payable,
        Prepaid = x.Prepaid,
        Rounding = x.Rounding,
        Allowance = x.Allowance,
        Charge = x.Charge,
        LinesComplete = x.LinesComplete,
        TaxGroupsComplete = x.TaxGroupsComplete,
        AdjustmentsComplete = x.AdjustmentsComplete,
        AllocationComplete = x.AllocationComplete,
        DocumentType = x.DocumentType?.ToString(),
        ConfirmSupplierTaxId = x.Fields.Any(f => f.FieldPath == "SupplierTaxId" && f.State == FieldState.Confirmed),
        Lines = x.Lines.OrderBy(l => l.LineNo).Select(l => new LineForm
        {
            LineNo = l.LineNo, Description = l.Description, Price = l.Price, Quantity = l.Quantity,
            PriceBaseQty = l.PriceBaseQty, Net = l.Net, Tax = l.Tax, Allowance = l.Allowance, Charge = l.Charge,
            RatePercent = l.TaxRate?.Fraction * 100m, Category = l.TaxCategory
        }).ToList(),
        TaxGroups = x.TaxGroups.Select(g => new GroupForm
        {
            Category = g.Category, RatePercent = g.Rate?.Fraction * 100m, TaxableBase = g.TaxableBase,
            Tax = g.Tax, AllocatedAllowance = g.AllocatedAllowance, AllocatedCharge = g.AllocatedCharge
        }).ToList()
    };

    private static TaxRate? Rate(decimal? percent) => percent.HasValue ? TaxRate.FromPercent(percent.Value) : null;

    private static bool Invalid(decimal? value, int scale = 4) => value is decimal amount &&
        (decimal.Round(amount, scale) != amount || amount is >= 1000000000000m or <= -1000000000000m);

    public static InvoiceData ToData(this InvoiceForm x)
    {
        if (x.Lines == null || x.TaxGroups == null ||
            x.DocumentType is not (null or "" or "Invoice" or "CreditNote") ||
            x.Currency is { Length: > 0 } code && (code.Length != 3 || !code.All(char.IsAsciiLetterUpper)) ||
            x.ConfirmSupplierTaxId && string.IsNullOrWhiteSpace(x.SupplierTaxId) ||
            new[] { x.Net, x.Tax, x.Gross, x.Payable, x.Allowance, x.Charge, x.Rounding, x.Prepaid }.Any(v => Invalid(v)) ||
            x.Lines.Any(l => l == null || l.Category?.Length > 20 || Invalid(l.Price, 6) || Invalid(l.Quantity, 6) ||
                Invalid(l.PriceBaseQty, 6) || Invalid(l.Net) || Invalid(l.Tax) || Invalid(l.RatePercent) ||
                Invalid(l.Allowance) || Invalid(l.Charge)) ||
            x.TaxGroups.Any(g => g == null || g.Category?.Length > 20 || Invalid(g.TaxableBase) || Invalid(g.Tax) ||
                Invalid(g.AllocatedAllowance) || Invalid(g.AllocatedCharge) || Invalid(g.RatePercent)))
            throw new ArgumentException("Invalid invoice fields.");
        return new InvoiceData
        {
            InvoiceNumber = x.InvoiceNumber,
            InvoiceDate = x.InvoiceDate,
            ServiceFrom = x.ServiceFrom,
            ServiceTo = x.ServiceTo,
            SupplierName = x.SupplierName,
            SupplierTaxId = x.SupplierTaxId,
            SupplierAddress = x.SupplierAddress,
            BuyerName = x.BuyerName,
            BuyerTaxId = x.BuyerTaxId,
            BuyerAddress = x.BuyerAddress,
            Currency = string.IsNullOrEmpty(x.Currency) ? null : x.Currency,
            Net = x.Net,
            Tax = x.Tax,
            Gross = x.Gross,
            Payable = x.Payable,
            Prepaid = x.Prepaid,
            Rounding = x.Rounding,
            Allowance = x.Allowance,
            Charge = x.Charge,
            LinesComplete = x.LinesComplete,
            TaxGroupsComplete = x.TaxGroupsComplete,
            AdjustmentsComplete = x.AdjustmentsComplete,
            AllocationComplete = x.AllocationComplete,
            DocumentType = string.IsNullOrEmpty(x.DocumentType) ? null : Enum.Parse<DocumentType>(x.DocumentType),
            Lines = x.Lines.Select(l => new InvoiceLine(l.LineNo)
            {
                Description = l.Description, Price = l.Price, Quantity = l.Quantity, PriceBaseQty = l.PriceBaseQty,
                Net = l.Net, Tax = l.Tax, Allowance = l.Allowance, Charge = l.Charge,
                TaxRate = Rate(l.RatePercent), TaxCategory = l.Category
            }).ToArray(),
            TaxGroups = x.TaxGroups.Select(g => new TaxGroup
            {
                Category = g.Category, Rate = Rate(g.RatePercent), TaxableBase = g.TaxableBase,
                Tax = g.Tax, AllocatedAllowance = g.AllocatedAllowance, AllocatedCharge = g.AllocatedCharge
            }).ToArray()
        };
    }
}
