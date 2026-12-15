using System.Text.Json;
using InvoiceValidation.Application;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace InvoiceValidation.Infrastructure;

public sealed class ScopeStore(ApplicationDbContext db) : IScopeStore
{
    private IQueryable<UserScopeRole> Grants(Guid actor) =>
        db.UserScopeRoles.Where(g => g.UserId == actor && db.Users.Any(u => u.Id == actor && u.Active));

    public Task<Membership[]> MembershipsAsync(Guid actor, CancellationToken ct) =>
        (from grant in Grants(actor)
         join scope in db.Scopes on grant.ScopeId equals scope.Id
         orderby scope.Name, scope.Id, grant.Role
         select new Membership(scope.Id, scope.Name, grant.Role)).ToArrayAsync(ct);

    public Task<UserRole[]> RolesAsync(Guid actor, Guid scope, CancellationToken ct) =>
        Grants(actor).Where(g => g.ScopeId == scope).Select(g => g.Role).ToArrayAsync(ct);

    public Task<DocumentSummary?> DocumentAsync(Guid actor, GetDocument query, CancellationToken ct) =>
        db.Documents.Where(d => d.ScopeId == query.ScopeId && d.Id == query.DocumentId &&
                Grants(actor).Any(g => g.ScopeId == d.ScopeId &&
                    (g.Role == UserRole.Operator || g.Role == UserRole.Controller)))
            .Select(d => new DocumentSummary(d.Id, d.OriginalName, d.CreatedAt, d.CurrentVersionId))
            .SingleOrDefaultAsync(ct);

    public async Task<OperationStatus> DecideAsync(Guid actor, DecideDuplicate command, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Hold both document pointers and the controller grant while checking freshness and writing the audit.
        var locked = await db.Database.SqlQuery<Guid>($"""
            SELECT c."Id" AS "Value" FROM "DuplicateCandidates" c
            JOIN "ValidationRuns" r ON r."Id" = c."RunId"
            JOIN "InvoiceVersions" v ON v."Id" = r."VersionId"
            JOIN "InvoiceVersions" other ON other."Id" = c."OtherVersionId"
            JOIN "Documents" d ON d."Id" = v."DocumentId"
            JOIN "Documents" peer ON peer."Id" = other."DocumentId"
            JOIN "UserScopeRoles" g ON g."ScopeId" = d."ScopeId"
            JOIN "AspNetUsers" u ON u."Id" = g."UserId"
            WHERE c."Id" = {command.CandidateId} AND d."ScopeId" = {command.ScopeId}
                AND peer."ScopeId" = d."ScopeId" AND g."UserId" = {actor}
                AND g."Role" = 'Controller' AND u."Active"
            FOR SHARE OF d, peer, g, u
            """).ToListAsync(ct);
        if (locked.Count == 0) return OperationStatus.NotFound;

        var run = await db.RunsForScope(command.ScopeId)
            .SingleAsync(r => r.Candidates.Any(c => c.Id == command.CandidateId), ct);
        var candidate = run.Candidates.Single(c => c.Id == command.CandidateId);
        if (!candidate.IsCurrent || candidate.Decision != DuplicateDecision.Pending)
            return OperationStatus.Conflict;

        candidate.Decide(command.Decision, actor, DateTimeOffset.UtcNow);
        var payload = JsonSerializer.Serialize(new { command.CandidateId, candidate.RunId, Decision = command.Decision.ToString() });
        db.AuditEvents.Add(new AuditEvent(command.ScopeId, "DuplicateDecided", payload)
            { ActorId = actor, DocumentId = run.Version.DocumentId });
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return OperationStatus.Success;
        }
        catch (DbUpdateConcurrencyException)
        {
            return OperationStatus.Conflict;
        }
    }
}
