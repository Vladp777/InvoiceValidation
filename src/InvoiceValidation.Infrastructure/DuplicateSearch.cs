using InvoiceValidation.Domain.Duplicates;
using InvoiceValidation.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace InvoiceValidation.Infrastructure;

public sealed class DuplicateSearch(ApplicationDbContext db)
{
    // The caller must authorize the scope before invoking this operation.
    public async Task<DuplicateSearchResult> SearchAsync(Guid scopeId, Guid versionId, Guid profileId,
        NumberMatchMode mode, CancellationToken cancellationToken = default)
    {
        var profile = await db.RuleProfiles.SingleAsync(
            p => p.Id == profileId && p.ScopeId == scopeId, cancellationToken);
        var current = db.InvoiceVersions.Include(v => v.Document)
            .Where(v => v.Document.ScopeId == scopeId && v.Document.CurrentVersionId == v.Id)
            .AsSplitQuery();
        var source = await current.SingleAsync(v => v.Id == versionId, cancellationToken);
        var candidates = current.Where(v => v.DocumentId != source.DocumentId);

        bool Usable(string field) => source.Data.Fields.Where(f => f.FieldPath == field)
            .Select(f => f.State).ToArray() is [] or [FieldState.Available or FieldState.Confirmed];

        // Keep incomplete inputs for diagnostics. The domain applies the final predicate.
        if (source.Data.InvoiceDate is { } date && Usable("InvoiceDate"))
        {
            var days = profile.Config.DateToleranceDays;
            var first = date.AddDays(-Math.Min(days, date.DayNumber));
            var last = date.AddDays(Math.Min(days, DateOnly.MaxValue.DayNumber - date.DayNumber));
            candidates = candidates.Where(v => v.Document.FileHash == source.Document.FileHash ||
                v.Data.InvoiceDate == null || v.Data.InvoiceDate >= first && v.Data.InvoiceDate <= last ||
                v.Data.Fields.Any(f => f.FieldPath == "InvoiceDate" &&
                    f.State != FieldState.Available && f.State != FieldState.Confirmed) ||
                v.Data.Fields.Count(f => f.FieldPath == "InvoiceDate") > 1);
        }
        if (source.Data.Currency is { Length: 3 } currency && currency.All(char.IsAsciiLetterUpper) && Usable("Currency"))
        {
            candidates = candidates.Where(v => v.Document.FileHash == source.Document.FileHash ||
                v.Data.Currency == null || v.Data.Currency == currency ||
                !System.Text.RegularExpressions.Regex.IsMatch(v.Data.Currency, "^[A-Z]{3}$") ||
                v.Data.Fields.Any(f => f.FieldPath == "Currency" &&
                    f.State != FieldState.Available && f.State != FieldState.Confirmed) ||
                v.Data.Fields.Count(f => f.FieldPath == "Currency") > 1);
        }

        var versions = await candidates.OrderBy(v => v.Id).ToListAsync(cancellationToken);
        return DuplicateMatcher.Search(source, profile, versions, mode, cancellationToken);
    }
}
