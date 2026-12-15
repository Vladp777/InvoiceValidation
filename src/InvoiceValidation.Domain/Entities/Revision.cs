using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Entities;

public static class Revision
{
    public static InvoiceData Apply(InvoiceData previous, InvoiceData input, bool confirmSupplierId)
    {
        var fields = previous.Fields.ToList();
        foreach (var (name, property) in InvoiceData.ScalarFields)
        {
            var value = property.GetValue(input);
            var supplierId = name == nameof(InvoiceData.SupplierTaxId);
            var wasConfirmed = fields.Any(f => f.FieldPath == name && f.State == FieldState.Confirmed);
            if (Equals(property.GetValue(previous), value) && (!supplierId || confirmSupplierId == wasConfirmed))
                continue;
            fields.RemoveAll(f => f.FieldPath == name);
            var state = value == null ? FieldState.Missing :
                supplierId && !confirmSupplierId ? FieldState.Available : FieldState.Confirmed;
            fields.Add(new(name, state));
        }

        // The original version retains the recognition evidence for replaced collections.
        if (!previous.Lines.OrderBy(l => l.LineNo).Select(l => l with { Id = default, VersionId = default })
                .SequenceEqual(input.Lines.OrderBy(l => l.LineNo).Select(l => l with { Id = default, VersionId = default })))
            fields.RemoveAll(f => f.FieldPath.StartsWith("Lines[", StringComparison.Ordinal));
        if (!previous.TaxGroups.Select(g => g with { Id = default, VersionId = default }).SequenceEqual(input.TaxGroups.Select(g => g with { Id = default, VersionId = default })))
            fields.RemoveAll(f => f.FieldPath.StartsWith("TaxGroups[", StringComparison.Ordinal));
        return input with { Fields = fields };
    }
}
