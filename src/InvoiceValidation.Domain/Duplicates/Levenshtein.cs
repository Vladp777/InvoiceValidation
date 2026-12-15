using System.Text;

namespace InvoiceValidation.Domain.Duplicates;

public readonly record struct TextComparison(int Distance, decimal Similarity);

public static class Levenshtein
{
    public static int Distance(string left, string right) => Measure(left, right).Distance;

    public static TextComparison? Compare(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return null;

        var (distance, length) = Measure(left, right);
        return new TextComparison(distance, (decimal)(length - distance) / length);
    }

    // Wagner-Fischer with one row. Count Unicode scalars, not UTF-16 code units.
    private static (int Distance, int Length) Measure(string left, string right)
    {
        if (left == right) return (0, left.EnumerateRunes().Count());
        if (left.Length > right.Length) (left, right) = (right, left);
        var columns = left.EnumerateRunes().ToArray();
        var row = Enumerable.Range(0, columns.Length + 1).ToArray();
        var i = 0;
        foreach (var symbol in right.EnumerateRunes())
        {
            var diagonal = row[0];
            row[0] = ++i;
            for (var j = 1; j <= columns.Length; j++)
            {
                var above = row[j];
                var substitution = diagonal + (columns[j - 1] == symbol ? 0 : 1);
                row[j] = Math.Min(substitution, 1 + Math.Min(above, row[j - 1]));
                diagonal = above;
            }
        }
        return (row[^1], Math.Max(i, columns.Length));
    }
}
