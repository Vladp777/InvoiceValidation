using InvoiceValidation.Application;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace InvoiceValidation.Infrastructure;

public sealed class ValidationReader(ApplicationDbContext db) : IValidationReader
{
    public Task<ValidationRun?> LatestAsync(Guid actor, Guid scopeId, Guid documentId, CancellationToken ct) =>
        db.RunsForScope(scopeId)
            .Where(r => r.Version.DocumentId == documentId && r.Version.Document.CurrentVersionId == r.VersionId &&
                r.Profile.ScopeId == scopeId &&
                db.Users.Any(u => u.Id == actor && u.Active) &&
                db.UserScopeRoles.Any(g => g.ScopeId == scopeId && g.UserId == actor &&
                    (g.Role == UserRole.Operator || g.Role == UserRole.Controller)))
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);
}
