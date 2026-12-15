using System.Text.Json;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace InvoiceValidation.Infrastructure;

public enum AdminResult { Saved, Invalid, Conflict, Forbidden }

public sealed class Administration(ApplicationDbContext db, UserManager<AppUser> users)
{
    public Task<RuleProfile?> LatestAsync(Guid scope, CancellationToken ct) =>
        db.RuleProfiles.Where(p => p.ScopeId == scope).OrderByDescending(p => p.VersionNo).FirstOrDefaultAsync(ct);

    public async Task<(string Name, UserRole Role)[]> MembersAsync(Guid scope, CancellationToken ct)
    {
        var rows = await (from g in db.UserScopeRoles join u in db.Users on g.UserId equals u.Id
                          where g.ScopeId == scope orderby u.UserName select new { u.UserName, g.Role }).ToArrayAsync(ct);
        return rows.Select(r => (r.UserName!, r.Role)).ToArray();
    }

    private async Task<bool> LockAsync(Guid scope, Guid actor, CancellationToken ct)
    {
        await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM "Scopes" WHERE "Id" = {scope} FOR NO KEY UPDATE
            """).ToListAsync(ct);
        return await db.UserScopeRoles.AnyAsync(g => g.ScopeId == scope && g.UserId == actor &&
            g.Role == UserRole.Administrator, ct);
    }

    public async Task<AdminResult> SaveAsync(Guid scope, Guid actor, int expected, RuleConfiguration config, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await LockAsync(scope, actor, ct)) return AdminResult.Forbidden;
        var old = await LatestAsync(scope, ct);
        if ((old?.VersionNo ?? 0) != expected) return AdminResult.Conflict;
        var profile = old?.Revise(actor, config) ?? new RuleProfile(scope, actor, config);
        db.AddRange(profile, new AuditEvent(scope, "ProfileCreated",
            JsonSerializer.Serialize(new { profile.Id, profile.VersionNo })) { ActorId = actor });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return AdminResult.Saved;
    }

    public async Task<AdminResult> AssignAsync(Guid scope, Guid actor, string name, UserRole role, string? password,
        bool remove, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await LockAsync(scope, actor, ct)) return AdminResult.Forbidden;
        var target = await users.FindByNameAsync(name);
        if (target == null && !remove && !string.IsNullOrEmpty(password))
        {
            target = new AppUser { UserName = name };
            if (!(await users.CreateAsync(target, password)).Succeeded) return AdminResult.Invalid;
        }
        else if (target == null || !string.IsNullOrEmpty(password)) return AdminResult.Invalid;
        var grant = await db.UserScopeRoles.SingleOrDefaultAsync(g =>
            g.ScopeId == scope && g.UserId == target.Id && g.Role == role, ct);
        var denied = remove ? grant == null || target.Id == actor && role == UserRole.Administrator
            : grant != null || target.Id == actor;
        if (!denied)
        {
            if (remove) db.Remove(grant!);
            else db.Add(new UserScopeRole(target.Id, scope, role));
        }
        db.Add(new AuditEvent(scope, denied ? "AccessChangeRejected" : remove ? "RoleRemoved" : "RoleGranted",
            JsonSerializer.Serialize(new { TargetId = target.Id, Role = role.ToString() })) { ActorId = actor });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return denied ? AdminResult.Conflict : AdminResult.Saved;
    }
}
