using InvoiceValidation.Application;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Infrastructure;

// Development fixture. Never infer invoice amounts from file bytes.
public sealed class SyntheticRecognizer : IInvoiceRecognizer
{
    public const string Model = "synthetic-v1";

    public Task<RecognitionResult> RecognizeAsync(Original original, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var data = new InvoiceData
        {
            InvoiceNumber = "TEST-" + original.Hash[..16],
            InvoiceDate = new DateOnly(2026, 1, 1),
            DocumentType = DocumentType.Invoice,
            SupplierName = "Synthetic Supplier",
            Currency = "EUR",
            LinesComplete = true, AdjustmentsComplete = true, AllocationComplete = true, TaxGroupsComplete = true,
            Lines = [new(1) { Quantity = 1, PriceBaseQty = 1, Price = 100m, Net = 100m, Tax = 19m,
                TaxCategory = "S", TaxRate = new(0.19m), Allowance = 0, Charge = 0 }],
            TaxGroups = [new() { Category = "S", Rate = new(0.19m), TaxableBase = 100m, Tax = 19m,
                AllocatedAllowance = 0, AllocatedCharge = 0 }],
            Net = 100m, Tax = 19m, Gross = 119m, Payable = 119m,
            Allowance = 0, Charge = 0, Prepaid = 0, Rounding = 0,
            Fields = [new("ServiceFrom", FieldState.ConfirmedAbsent), new("ServiceTo", FieldState.ConfirmedAbsent)]
        };
        return Task.FromResult(new RecognitionResult(data, Model));
    }
}
