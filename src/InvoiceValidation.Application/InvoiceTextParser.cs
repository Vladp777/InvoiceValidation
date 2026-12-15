using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Application;

public static class InvoiceTextParser
{
    // Only trust a multiline letterhead if the company name repeats in the footer.
    private static string? HeaderCompany(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.TrimEntries);
        bool Matches(string s, string pattern) => Regex.IsMatch(s, pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        var heading = Array.FindIndex(lines, s => Matches(s, @"\binvoice\b"));
        if (heading is < 1 or > 12) return null;
        var parts = new List<string>();
        foreach (var line in lines.Take(heading))
        {
            if (!line.Any(char.IsLetter)) continue;
            if (Matches(line, @"\b(?:buyer|customer|bill to|ship to|recipient)\b")) return null;
            if (Matches(line, @"^(?:Ltd\.?|Limited|GmbH|LLC|Inc\.?|PLC)$"))
            {
                var name = string.Join(" ", parts);
                if (parts.Count is < 1 or > 4 || name.Length < 4) return null;
                return lines.Skip(heading + 1).Any(s => s.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase))
                    ? name + " " + line : null;
            }
            if (line.Length > 60 || !Matches(line, @"^[\p{L} .&'’-]+$")) return null;
            parts.Add(line);
        }
        return null;
    }

    public static RecognitionResult Parse(string text, string? layout = null)
    {
        text = text.Replace("\0", "").Trim();
        var fields = new List<ExtractedField> { new("RecognitionText", FieldState.Available) { RawValue = text } };
        if (!string.IsNullOrWhiteSpace(layout))
            fields.Add(new("RecognitionLayout", FieldState.Available) { RawValue = layout });
        string? Find(string path, string label)
        {
            var matches = Regex.Matches(text, @"(?im)^[ \t]*(?:" + label + @")(?:[ \t]*[:#№][ \t]*|[ \t]+)([^\r\n]+)\r?$",
                RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            var values = matches.Select(m => m.Groups[1].Value.Trim()).Distinct().ToArray();
            // In two-column layouts the buyer address can precede the invoice label.
            if (values.Length == 0 && path is "InvoiceNumber" or "InvoiceDate")
            {
                var pattern = path == "InvoiceNumber"
                    ? @"\bInvoice[ \t]+(?:number|no\.?|id)[ \t:#№]+([\w./-]+)[ \t]*\r?$"
                    : @"\bInvoice[ \t]+date[ \t:#]+([0-9./-]+)[ \t]*\r?$";
                values = Regex.Matches(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline |
                    RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
                    .Select(m => m.Groups[1].Value).Distinct().ToArray();
            }
            if (values.Length == 0 && path == "SupplierName" && layout != null &&
                HeaderCompany(text) is string company)
                values = [company];
            if (values.Length == 0) return null;
            var value = values.Length == 1 ? values[0] : null;
            fields.Add(new(path, value == null ? FieldState.Unrecognized : FieldState.Available) { RawValue = value });
            return value;
        }

        decimal? Money(string path, string label)
        {
            var raw = Find(path, label);
            if (raw == null) return null;
            var normalized = Regex.Replace(raw, @"(?i)\b(EUR|UAH|USD|GBP|PLN|грн)\b|[€₴$]", "").Trim();
            if (Regex.IsMatch(normalized, @"^[+-]?(?:\d{1,3}(?:[ \u00a0]\d{3})+|\d+)(?:[,.]\d{1,2})?$") &&
                decimal.TryParse(normalized.Replace(" ", "").Replace("\u00a0", "").Replace(',', '.'),
                    NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                && number is > -1000000000000m and < 1000000000000m)
                return number;
            fields[^1] = fields[^1] with { State = FieldState.InvalidFormat };
            return null;
        }

        DateOnly? Date(string path, string label)
        {
            var raw = Find(path, label);
            if (raw == null) return null;
            if (DateOnly.TryParseExact(raw, ["yyyy-MM-dd", "dd.MM.yyyy", "dd/MM/yyyy"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return parsed;
            fields[^1] = fields[^1] with { State = FieldState.InvalidFormat };
            return null;
        }
        var currency = Find("Currency", "Currency|Валюта|Währung")?.ToUpperInvariant();
        if (currency != null && !Regex.IsMatch(currency, "^[A-Z]{3}$"))
        {
            fields[^1] = fields[^1] with { State = FieldState.InvalidFormat };
            currency = null;
        }
        else if (currency == null && fields.All(f => f.FieldPath != "Currency"))
        {
            var codes = Regex.Matches(text, @"\b(EUR|USD|UAH|GBP|PLN)\b").Select(m => m.Value).Distinct().ToArray();
            if (codes.Length == 1) currency = codes[0];
        }

        var number = Find("InvoiceNumber", @"Invoice(?: number| no\.?| id)?(?![ \t]+(?:date|total)\b)|Рахунок(?:-фактура)?|Номер рахунку|Rechnungsnummer|Credit note");
        var data = new InvoiceData
        {
            InvoiceNumber = number, InvoiceDate = Date("InvoiceDate", @"Invoice date|Date|Дата(?: рахунку)?|Rechnungsdatum"),
            ServiceFrom = Date("ServiceFrom", "Service from|Початок послуг"),
            ServiceTo = Date("ServiceTo", "Service to|Кінець послуг"),
            SupplierAddress = Find("SupplierAddress", "Supplier address|Адреса постачальника"),
            BuyerAddress = Find("BuyerAddress", "Buyer address|Адреса покупця"),
            Currency = currency,
            DocumentType = Regex.IsMatch(text, @"(?i)\b(credit note|gutschrift|коригування)\b") ? DocumentType.CreditNote :
                Regex.IsMatch(text, @"(?i)\b(invoice|рахунок|рахунку|rechnung|rechnungsnummer)\b") ? DocumentType.Invoice : null,
            SupplierName = Find("SupplierName", @"Supplier(?![ \t]+(?:tax|address))|Vendor|Постачальник|Продавець|Lieferant"),
            SupplierTaxId = Find("SupplierTaxId", @"Supplier tax id|VAT ID|ЄДРПОУ|ІПН(?![ \t]+покупця)"),
            BuyerName = Find("BuyerName", @"Customer|Buyer(?![ \t]+(?:tax|address))|Bill to|Покупець|Отримувач|Kunde"),
            BuyerTaxId = Find("BuyerTaxId", "Buyer tax id|ІПН покупця"),
            Net = Money("Net", "Net|Subtotal|Total excl. VAT|Без ПДВ|Сума без ПДВ|Разом без ПДВ|Netto"),
            Tax = Money("Tax", @"VAT(?![ \t]+ID)(?: \d+%)?|Tax|Total tax|ПДВ(?: \d+%)?|Сума ПДВ|MwSt\.?"),
            Gross = Money("Gross", @"Gross|Invoice total|Grand total|Total(?![ \t]+(?:excl|tax))|Разом з ПДВ|Всього з ПДВ|Всього|Brutto"),
            Payable = Money("Payable", "Amount due|Payable|До сплати|Сума до сплати|Zahlbetrag"),
            Allowance = Money("Allowance", "Discount|Знижка"), Charge = Money("Charge", "Charge|Нарахування"),
            Prepaid = Money("Prepaid", "Prepaid|Аванс"), Rounding = Money("Rounding", "Rounding|Округлення"),
            Fields = fields
        };
        return new(data, layout == null ? "local-poppler-tesseract-v1" : "local-poppler-tesseract-v2");
    }
}

