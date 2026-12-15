using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceValidation.Domain;
using InvoiceValidation.Domain.Entities;

namespace InvoiceValidation.Application;

public enum CorrectionMode { Baseline, Text, MathOnly, Combined, SpatialExact, Soft }
public record Suggestion(string Path, string Raw, decimal Value, decimal Score, string Reason);

public static class OcrCorrection
{
    private static readonly string[] Paths = ["Net", "Tax", "Gross"];
    private static readonly string[][] Labels =
    [
        ["Net", "Subtotal", "Без ПДВ", "Сума без ПДВ", "Разом без ПДВ", "Netto"],
        ["Tax", "VAT", "ПДВ", "Сума ПДВ", "MwSt"],
        ["Gross", "Total", "Total Amount", "Invoice total", "Grand total", "Разом з ПДВ", "Всього з ПДВ", "Всього", "Brutto"]
    ];

    private static int Match(string label)
    {
        var scores = Labels.Select((names, index) => (index,
            score: names.Max(name => WeightedLevenshtein.Similarity(label, name))))
            .OrderByDescending(x => x.score).ToArray();
        return scores[0].score >= .80m && scores[0].score - scores[1].score >= .10m
            ? scores[0].index : -1;
    }

    private static string? Normalize(string? raw)
    {
        if (raw is null || raw.Length > 40) return null;
        var s = Regex.Replace(raw, @"(?i)\b(EUR|UAH|USD|GBP|PLN|грн)\b|[€₴$]", "").Trim();
        var digits = new string(s.Select(WeightedLevenshtein.Digit).ToArray());
        if (!Regex.IsMatch(digits, @"^[+-]?(?:[0-9]{1,3}(?:[ \u00a0][0-9]{3})+|[0-9]+)(?:[,.][0-9]{1,2})?$"))
            return null;
        return s.Replace(" ", "").Replace("\u00a0", "").Replace(',', '.');
    }

    public static Suggestion[] Propose(InvoiceData data, CorrectionMode mode = CorrectionMode.Combined)
    {
        if (mode == CorrectionMode.Baseline) return [];
        if (data.Fields.FirstOrDefault(f => f.FieldPath == "RecognitionLayout")?.RawValue is { Length: > 0 } layout)
            return SpatialAmounts.Propose(layout, data, mode);
        if (mode is CorrectionMode.SpatialExact or CorrectionMode.Soft) return [];
        return FromText(data, mode);
    }

    internal static Suggestion[] FromText(InvoiceData data, CorrectionMode mode)
    {
        var fuzzy = mode is CorrectionMode.Text or CorrectionMode.Combined;
        decimal?[] values = [data.Net, data.Tax, data.Gross];
        var fields = Paths.Select(path => data.Fields.FirstOrDefault(f => f.FieldPath == path)).ToArray();
        var raw = fields.Select(f => f?.RawValue).ToArray();
        var labels = new string?[3];
        var text = data.Fields.FirstOrDefault(f => f.FieldPath == "RecognitionText")?.RawValue;
        if (fuzzy && text is { Length: <= 100000 } && fields.Any(f => f == null))
        {
            foreach (var line in text.Split('\n').Take(500))
            {
                int sep = line.IndexOf(':');
                if (sep is < 3 or > 30 || line.Length > 80) continue;
                var label = line[..sep].Trim();
                var k = Match(label);
                if (k < 0 || fields[k] != null || values[k] != null) continue;
                // Repeated labels are ambiguous, including further occurrences.
                raw[k] = labels[k] == null ? line[(sep + 1)..].Trim() : null;
                labels[k] = label;
            }
        }

        var candidates = new List<Suggestion>();
        for (int i = 0; i < 3; i++)
        {
            var s = Normalize(raw[i]);
            if (s == null) continue;
            var digits = new string(s.Select(WeightedLevenshtein.Digit).ToArray());
            if (!decimal.TryParse(digits, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var parsed) || Math.Abs(parsed) >= 1_000_000_000_000m) continue;
            var expected = i switch
            {
                0 => data.Gross - data.Tax,
                1 => data.Gross - data.Net,
                _ => data.Net + data.Tax
            };
            var source = labels[i] == null ? raw[i]! : $"{labels[i]}: {raw[i]}";
            var reason = labels[i] == null ? "Схожі символи" : "Зіставлення підпису";
            if (expected == null && mode != CorrectionMode.Text) continue;
            if (mode == CorrectionMode.Text)
            {
                if (values[i] != null || !s.Any(char.IsAsciiDigit)) continue;
                var similarity = WeightedLevenshtein.Similarity(s, digits);
                if (similarity >= .85m)
                    candidates.Add(new(Paths[i], source, parsed, similarity, reason));
                continue;
            }
            var target = expected!.Value;
            if (Math.Abs(target) >= 1_000_000_000_000m || decimal.Round(target, 2) != target ||
                values[i] is decimal old && Math.Abs(old - target) <= .01m) continue;
            var scale = s.Contains('.') ? s.Length - s.IndexOf('.') - 1 : 0;
            var representation = target.ToString("F" + Math.Max(scale, target == decimal.Truncate(target) ? 0 : 2),
                CultureInfo.InvariantCulture);
            var sim = fuzzy ? WeightedLevenshtein.Similarity(s, representation) : 1m;
            // Format and MR-08 are mandatory. Rank only admissible reconstructions.
            var score = sim;
            if (score >= .75m)
                candidates.Add(new(Paths[i], source, target, score,
                    labels[i] == null ? "MR-08 · нетто + ПДВ = підсумок" : reason + " та MR-08"));
        }
        if (mode == CorrectionMode.Text || candidates.Count < 2) return candidates.ToArray();
        var ranked = candidates.OrderByDescending(x => x.Score).ToArray();
        return ranked[0].Score - ranked[1].Score >= .075m ? [ranked[0]] : [];
    }
}

