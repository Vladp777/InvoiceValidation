using System.Text.Json;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Duplicates;

public enum NumberMatchMode { Exact, Fuzzy }

public sealed record DuplicateSearchResult(
    IReadOnlyList<DuplicateMatch> Matches,
    IReadOnlyList<Guid> IncompleteVersionIds,
    IReadOnlyList<Guid> IdenticalFileVersionIds,
    bool SearchComplete);

public static class DuplicateMatcher
{
    public static string? NormalizeNumber(string? value, bool ignoreCase)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return ignoreCase ? trimmed.ToUpperInvariant() : trimmed;
    }

    public static string? NormalizeSupplier(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null :
            string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    public static DuplicateSearchResult Search(InvoiceVersion source, RuleProfile profile,
        IEnumerable<InvoiceVersion> candidates, NumberMatchMode mode, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Document.ScopeId != profile.ScopeId)
            throw new ArgumentException("Profile belongs to another scope.", nameof(profile));
        if (source.Document.CurrentVersionId != source.Id)
            throw new InvalidOperationException("Search requires the current version.");
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));

        var config = profile.Config;
        var input = Features.Read(source.Data, config.IgnoreInvoiceNumberCase);
        var seen = new HashSet<Guid>();
        var matches = new List<DuplicateMatch>();
        var incomplete = new List<Guid>();
        var identical = new List<Guid>();
        foreach (var other in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (other.DocumentId == source.DocumentId || other.Document.ScopeId != profile.ScopeId ||
                other.Document.CurrentVersionId != other.Id || !seen.Add(other.Id))
                continue;

            if (source.Document.FileHash == other.Document.FileHash) identical.Add(other.Id);
            var target = Features.Read(other.Data, config.IgnoreInvoiceNumberCase);
            int? dateDelta = input.Date is { } date && target.Date is { } otherDate
                ? Math.Abs(date.DayNumber - otherDate.DayNumber) : null;
            decimal? grossDelta = input.Gross is { } gross && target.Gross is { } otherGross
                ? Math.Abs(gross - otherGross) : null;
            if (Different(input.Currency, target.Currency) ||
                input.Type.HasValue && target.Type.HasValue && input.Type != target.Type ||
                dateDelta > config.DateToleranceDays || grossDelta > config.GrossTolerance ||
                Different(input.TaxId, target.TaxId))
                continue;

            var confirmed = input.ConfirmedId && target.ConfirmedId;
            if (!input.Complete || !target.Complete || !confirmed && (input.Name == null || target.Name == null))
            {
                incomplete.Add(other.Id);
                continue;
            }

            var supplier = Levenshtein.Compare(input.Name, target.Name);
            if (!confirmed && supplier!.Value.Similarity < config.SupplierSimilarityThreshold) continue;

            if (mode == NumberMatchMode.Exact && input.Number != target.Number) continue;
            var number = Levenshtein.Compare(input.Number, target.Number)!.Value;
            if (mode == NumberMatchMode.Fuzzy && number.Similarity < config.NumberSimilarityThreshold) continue;

            var evidence = JsonSerializer.Serialize(new
            {
                Mode = mode.ToString(),
                SupplierBasis = confirmed ? "ConfirmedTaxId" : "Name",
                CurrencyEqual = true,
                DocumentTypeEqual = true,
                DateDeltaDays = dateDelta,
                GrossDelta = grossDelta,
                config.DateToleranceDays,
                config.GrossTolerance,
                config.NumberSimilarityThreshold,
                config.SupplierSimilarityThreshold,
                config.IgnoreInvoiceNumberCase
            });
            matches.Add(new DuplicateMatch(other, evidence, number.Distance, number.Similarity, supplier?.Similarity));
        }

        return new(matches.AsReadOnly(), incomplete.AsReadOnly(), identical.AsReadOnly(),
            input.Complete && incomplete.Count == 0);
    }

    private static bool Different(string? a, string? b) => a != null && b != null && a != b;

    private sealed record Features(string? Number, string? Name, string? TaxId, bool ConfirmedId,
        string? Currency, DocumentType? Type, DateOnly? Date, decimal? Gross)
    {
        public bool Complete => Number != null && (ConfirmedId || Name != null) &&
            Currency != null && Type != null && Date != null && Gross != null;

        public static Features Read(InvoiceData data, bool ignoreCase)
        {
            var states = new Dictionary<string, FieldState>();
            foreach (var field in data.Fields)
                if (!states.TryAdd(field.FieldPath, field.State))
                    states[field.FieldPath] = FieldState.Unrecognized;

            bool Usable(string path) => !states.TryGetValue(path, out var state) ||
                state is FieldState.Available or FieldState.Confirmed;

            var id = Usable(nameof(data.SupplierTaxId)) && !string.IsNullOrWhiteSpace(data.SupplierTaxId)
                ? data.SupplierTaxId.Trim() : null;
            return new(
                Usable(nameof(data.InvoiceNumber)) ? NormalizeNumber(data.InvoiceNumber, ignoreCase) : null,
                Usable(nameof(data.SupplierName)) ? NormalizeSupplier(data.SupplierName) : null,
                id, id != null && states.GetValueOrDefault(nameof(data.SupplierTaxId)) == FieldState.Confirmed,
                Usable(nameof(data.Currency)) && data.Currency is { Length: 3 } code &&
                    code.All(char.IsAsciiLetterUpper) ? code : null,
                Usable(nameof(data.DocumentType)) && data.DocumentType is { } type && Enum.IsDefined(type) ? type : null,
                Usable(nameof(data.InvoiceDate)) ? data.InvoiceDate : null,
                Usable(nameof(data.Gross)) ? data.Gross : null);
        }
    }
}
