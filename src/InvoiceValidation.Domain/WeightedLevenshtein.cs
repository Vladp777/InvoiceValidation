namespace InvoiceValidation.Domain;

public static class WeightedLevenshtein
{
    public static char Digit(char c) => char.ToUpperInvariant(c) switch
    {
        'O' or 'О' => '0', 'I' or 'І' or 'L' => '1', 'Z' => '2',
        'S' => '5', 'B' or 'В' => '8', _ => c
    };

    public static decimal Similarity(string a, string b)
    {
        a = a.ToUpperInvariant();
        b = b.ToUpperInvariant();
        if (a == b) return 1;
        var row = Enumerable.Range(0, b.Length + 1).Select(x => (decimal)x).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                var x = a[i - 1];
                var y = b[j - 1];
                var cost = x == y ? 0m : Digit(x) == Digit(y) ? .25m : 1m;
                row[j] = Math.Min(diagonal + cost, Math.Min(above, row[j - 1]) + 1);
                diagonal = above;
            }
        }
        return 1 - row[^1] / Math.Max(a.Length, b.Length);
    }
}
