using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceValidation.Domain;
using InvoiceValidation.Domain.Entities;

namespace InvoiceValidation.Application;

internal static class SpatialAmounts
{
    private static readonly string[] Paths = ["Net", "Tax", "Gross"];
    private static readonly string[][] Names =
    [
        ["NET TOTAL", "SUBTOTAL", "NET", "NETTO", "СУМА БЕЗ ПДВ", "БЕЗ ПДВ"],
        ["VAT TOTAL", "TOTAL TAX", "SALES_TAX", "SALES TAX", "TAX RATE", "TAX", "VAT", "GST", "HST", "ST", "ПДВ", "СУМА ПДВ", "MWST"],
        ["GRAND TOTAL", "INVOICE TOTAL", "TOTAL AMOUNT", "TOTAL", "GROSS", "BRUTTO", "ВСЬОГО", "ВСЬОГО З ПДВ"]
    ];

    private sealed record Word(int Page, int X, int Y, int Width, int Height, string Text)
    {
        public int Center => X + Width / 2;
        public int Middle => Y + Height / 2;
    }

    private sealed record Candidate(int Field, Word Token, decimal Value, string Label, decimal Text, decimal Position)
    {
        public decimal Score => (Text + Position) / 2;
    }

    private static IEnumerable<Word> Read(string tsv)
    {
        using var reader = new StringReader(tsv);
        int page = 0;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("level\t", StringComparison.Ordinal)) { page++; continue; }
            if (page == 0 || !line.StartsWith("5\t", StringComparison.Ordinal)) continue;
            var p = line.Split('\t', 12);
            if (p.Length != 12 || p[11].Length is 0 or > 48 ||
                !int.TryParse(p[6], out int x) || !int.TryParse(p[7], out int y) ||
                !int.TryParse(p[8], out int width) || !int.TryParse(p[9], out int height) ||
                x is < 0 or > 100000 || y is < 0 or > 100000 ||
                width is <= 0 or > 100000 || height is <= 0 or > 100000) continue;
            yield return new(page, x, y, width, height, p[11].Trim());
        }
    }

    private static decimal? Money(string token, bool fuzzy)
    {
        var s = Regex.Replace(token.TrimStart('#'), @"^(?:[ACU]?\$|US\$|[€£₴]|USD|EUR|CAD|AUD|GBP|UAH)", "",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!s.Any(char.IsAsciiDigit)) return null;
        if (fuzzy) s = new string(s.Select(WeightedLevenshtein.Digit).ToArray());
        if (!Regex.IsMatch(s, @"^-?(?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]+)\.[0-9]{2}$"))
        {
            if (!Regex.IsMatch(s, @"^-?(?:[0-9]{1,3}(?:\.[0-9]{3})+|[0-9]+),[0-9]{2}$")) return null;
            s = s.Replace(".", "").Replace(',', '.');
        }
        return decimal.TryParse(s.Replace(",", ""), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var n) && n is > -1000000000000m and < 1000000000000m ? n : null;
    }

    private static (int Field, int Length, decimal Similarity)? Label(Word[] words, int i, bool fuzzy)
    {
        string label = "";
        (int Field, int Length, decimal Similarity)? best = null;
        for (int j = i; j < Math.Min(i + 3, words.Length); j++)
        {
            var w = words[j];
            if (j > i && (Math.Abs(w.Middle - words[i].Middle) > words[i].Height ||
                w.X < words[j-1].X || w.X - words[j-1].X - words[j-1].Width > 3 * w.Height)) break;
            label += (j == i ? "" : " ") + w.Text.Trim(':', '.').ToUpperInvariant();
            if (label.EndsWith("_SALES_TAX", StringComparison.Ordinal)) label = "SALES_TAX";
            for (int k = 0; k < Names.Length; k++)
            foreach (var name in Names[k])
            {
                if (Math.Abs(name.Length - label.Length) > 1 || name.Count(c => c == ' ') != j-i) continue;
                var sim = name == label ? 1m : fuzzy && name.Length >= 3
                    ? WeightedLevenshtein.Similarity(name, label) : 0m;
                if (sim >= .82m && (best == null || sim >= best.Value.Similarity))
                    best = (k, j-i+1, sim);
            }
        }
        return best;
    }

    private static IEnumerable<Candidate> Find(Word[] words, bool fuzzy)
    {
        var amounts = words.Select(w => (Token: w, Value: Money(w.Text, fuzzy)))
            .Where(a => a.Value.HasValue).Take(500).ToArray();
        var rates = new List<(string Rate, Candidate Amount)>();
        for (int i = 0; i < words.Length; i++)
        {
            var first = words[i];
            if (!first.Text.Any(char.IsLetter) || Label(words, i, fuzzy) is not { } label) continue;
            var last = words[i + label.Length - 1];
            var caption = string.Join(" ", words[i..(i + label.Length)].Select(x => x.Text));
            i += label.Length - 1;
            var right = last.X + last.Width;
            var center = (first.X + right) / 2;
            var rate = caption.Equals("TAX RATE", StringComparison.OrdinalIgnoreCase) && i + 1 < words.Length
                && Regex.IsMatch(words[i+1].Text, @"^[0-9]{1,3}([.,][0-9]+)?%$") ? words[i+1].Text : null;
            bool foundRight = false;
            foreach (var (w, value) in amounts)
            {
                var h = Math.Max(first.Height, w.Height);
                int dy = w.Middle - first.Middle;
                int dx = Math.Abs(w.Center - center);
                decimal position;
                if (w.X >= right && Math.Abs(dy) <= h * .7m)
                {
                    foundRight = true;
                    position = 1m - Math.Min(.25m, (w.X - right) / (200m * h)) - .2m * Math.Abs(dy) / h;
                }
                else if (rate == null && !foundRight && dy > 0 && dy <= 4 * h && dx <= Math.Max(3 * h, (right-first.X)/2))
                    position = .99m - .03m * dy / h - .05m * dx / h;
                else continue;
                var candidate = new Candidate(label.Field, w, value!.Value, caption, label.Similarity, position);
                if (rate == null) yield return candidate;
                else rates.Add((rate, candidate));
            }
        }
        // A single printed tax component cannot stand for the whole tax across rates.
        if (rates.Count > 0 && rates.DistinctBy(x => x.Rate).Count() == rates.Count &&
            rates.DistinctBy(x => x.Amount.Token).Count() == rates.Count)
        {
            var sum = rates.Sum(r => r.Amount.Value);
            if (sum is > -1000000000000m and < 1000000000000m)
                yield return rates[0].Amount with
                {
                    Value = sum,
                    Label = "TAX RATE",
                    Token = rates[0].Amount.Token with { Text = string.Join(" + ", rates.Select(r => r.Amount.Token.Text)) },
                    Position = rates.Min(r => r.Amount.Position)
                };
        }
    }

    // Experimental per-field ranking. Missing evidence gets neutral arithmetic support.
    private static Suggestion[] RankSoft(Candidate[][] groups, decimal?[] before)
    {
        decimal Support(Candidate c)
        {
            var others = groups[(c.Field + 1) % 3];
            var last = groups[(c.Field + 2) % 3];
            decimal? best = null;
            foreach (var a in others)
            foreach (var b in last)
            {
                if (a.Token.Page != c.Token.Page || b.Token.Page != c.Token.Page ||
                    a.Token == b.Token || c.Token == a.Token || c.Token == b.Token) continue;
                static decimal Signed(Candidate x) => x.Field == 2 ? -x.Value : x.Value;
                var delta = Math.Abs(Signed(a) + Signed(b) + Signed(c));
                var scale = Math.Max(.01m, .01m * Math.Max(Math.Abs(c.Value), Math.Max(Math.Abs(a.Value), Math.Abs(b.Value))));
                best = Math.Max(best ?? 0m, 1m / (1m + Math.Max(0m, delta - .01m) / scale));
            }
            return best ?? .5m;
        }

        var picks = new List<(Candidate Item, decimal Score)>();
        foreach (var group in groups)
        {
            var top = group.Select(c => (Item: c, Score: .8m * c.Score + .2m * Support(c)))
                .OrderByDescending(x => x.Score).DistinctBy(x => x.Item.Value).Take(2).ToArray();
            if (top.Length > 0 && top[0].Score >= .78m &&
                (top.Length == 1 || top[0].Score - top[1].Score >= .025m)) picks.Add(top[0]);
        }
        return picks.Where(p => picks.All(q => q.Item.Token.Page == p.Item.Token.Page) &&
                picks.Count(q => q.Item.Token == p.Item.Token) == 1 && p.Item.Value != before[p.Item.Field])
            .Select(p => new Suggestion(Paths[p.Item.Field], $"{p.Item.Label} · {p.Item.Token.Text}",
                p.Item.Value, p.Score, "Експериментальна підказка, звірити з оригіналом")).ToArray();
    }

    public static Suggestion[] Propose(string tsv, InvoiceData data, CorrectionMode mode)
    {
        bool fuzzy = mode is CorrectionMode.Text or CorrectionMode.Combined or CorrectionMode.Soft;
        bool math = mode is CorrectionMode.MathOnly or CorrectionMode.Combined;
        decimal?[] before = [data.Net, data.Tax, data.Gross];
        var words = Read(tsv).Take(10001).ToArray();
        if (words.Length > 10000) return [];
        var candidates = words.GroupBy(w => w.Page)
            .SelectMany(page => Find(page.ToArray(), fuzzy)).ToArray();
        var groups = Enumerable.Range(0, 3).Select(k => candidates.Where(c => c.Field == k)
            .OrderByDescending(c => c.Score).DistinctBy(c => c.Token).Take(10).ToArray()).ToArray();
        if (mode == CorrectionMode.Soft) return RankSoft(groups, before);
        if (math && groups.Any(g => g.Length == 0) && words.Length > 0 && words[^1].Page == 1)
            return OcrCorrection.FromText(data, mode);
        var selected = new List<Candidate>();
        if (math)
        {
            var triples = (from n in groups[0] from t in groups[1] from g in groups[2]
                where n.Token.Page == t.Token.Page && t.Token.Page == g.Token.Page &&
                      n.Token != t.Token && n.Token != g.Token && t.Token != g.Token &&
                      Math.Abs(n.Value + t.Value - g.Value) <= .01m
                orderby n.Score + t.Score + g.Score descending
                select (Items: new[] { n,t,g }, Score: (n.Score + t.Score + g.Score)/3))
                .DistinctBy(x => (x.Items[0].Value,x.Items[1].Value,x.Items[2].Value)).Take(2).ToArray();
            if (triples.Length == 0 || triples.Length == 2 && triples[0].Score - triples[1].Score < .025m)
                return [];
            selected.AddRange(triples[0].Items);
        }
        else
        {
            foreach (var group in groups)
            {
                var top = group.DistinctBy(c => c.Value).Take(2).ToArray();
                if (top.Length == 1 || top.Length == 2 && top[0].Score - top[1].Score >= .025m)
                    selected.Add(top[0]);
            }
            selected = selected.GroupBy(x => x.Token).Where(g => g.Count() == 1).Select(g => g.Single()).ToList();
        }
        return selected.Where(c => c.Value != before[c.Field]).Select(c => new Suggestion(Paths[c.Field],
            $"{c.Label} · {c.Token.Text}", c.Value, c.Score,
            math ? "Розташування та MR-08 для всієї трійки" : "Підпис і розташування")).ToArray();
    }
}

