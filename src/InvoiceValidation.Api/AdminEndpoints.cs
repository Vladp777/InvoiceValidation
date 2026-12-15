using System.Collections.Immutable;
using System.Security.Claims;
using InvoiceValidation.Application;
using InvoiceValidation.Contracts;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using InvoiceValidation.Infrastructure;

namespace InvoiceValidation.Api;

internal static partial class ApiEndpoints
{
    private static async Task<IResult> Members(Guid scopeId, ClaimsPrincipal user, ScopeAccess access,
        Administration admin, CancellationToken ct)
    {
        if (!await access.AllowsAsync(Actor(user), scopeId, Permission.ManageAccess, ct)) return Results.Problem(statusCode: 403);
        return Results.Ok((await admin.MembersAsync(scopeId, ct)).Select(m => new GrantDto(m.Name, m.Role.ToString())));
    }

    private static Task<IResult> Grant(Guid scopeId, AccountForm request, ClaimsPrincipal user, Administration admin, CancellationToken ct)
        => ChangeMember(scopeId, request.UserName, request.Role, request.Password, user, admin, false, ct);

    private static Task<IResult> Revoke(Guid scopeId, GrantDto request, ClaimsPrincipal user, Administration admin, CancellationToken ct)
        => ChangeMember(scopeId, request.UserName, request.Role, null, user, admin, true, ct);

    private static async Task<IResult> ChangeMember(Guid scope, string name, string role, string? password,
        ClaimsPrincipal user, Administration admin, bool remove, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || password?.Length > 1024 ||
            !Enum.TryParse<UserRole>(role, out var value) || value.ToString() != role || !Enum.IsDefined(value))
            return Results.Problem(statusCode: 400);
        return AdminResponse(await admin.AssignAsync(scope, Actor(user), name.Trim(), value, password, remove, ct));
    }

    private static IResult AdminResponse(AdminResult result) => result switch
    {
        AdminResult.Saved => Results.NoContent(),
        AdminResult.Forbidden => Results.Problem(statusCode: 403),
        AdminResult.Conflict => Results.Problem(statusCode: 409, title: "Зміна недоступна. Перевірте актуальність даних та власні ролі."),
        _ => Results.Problem(statusCode: 400, title: "Перевірте логін і пароль. Для наявного користувача залиште пароль порожнім.")
    };

    private static async Task<IResult> Profile(Guid scopeId, ClaimsPrincipal user, ScopeAccess access,
        Administration admin, CancellationToken ct)
    {
        if (!await access.AllowsAsync(Actor(user), scopeId, Permission.ManageProfiles, ct)) return Results.Problem(statusCode: 403);
        var p = await admin.LatestAsync(scopeId, ct);
        if (p == null) return Results.Ok(new ProfileForm());
        var c = p.Config;
        return Results.Ok(new ProfileForm
        {
            Version = p.VersionNo, AbsoluteTolerance = c.AbsoluteTolerance, GrossTolerance = c.GrossTolerance,
            NumberThreshold = c.NumberSimilarityThreshold, SupplierThreshold = c.SupplierSimilarityThreshold,
            DateToleranceDays = c.DateToleranceDays, RequiredFields = string.Join(", ", c.RequiredFields),
            IgnoreNumberCase = c.IgnoreInvoiceNumberCase, NetPriceBeforeAdjustments = c.NetPriceBeforeAdjustments,
            RateCategories = string.Join(", ", c.TaxByRate.Where(t => t.Value).Select(t => t.Key))
        });
    }

    private static string[] Parts(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();

    private static async Task<IResult> ReviseProfile(Guid scopeId, ProfileForm input, ClaimsPrincipal user,
        ScopeAccess access, Administration admin, CancellationToken ct)
    {
        if (!await access.AllowsAsync(Actor(user), scopeId, Permission.ManageProfiles, ct)) return Results.Problem(statusCode: 403);
        var previous = (await admin.LatestAsync(scopeId, ct))?.Config ?? new RuleConfiguration(0, 0, 0, 0, 0, 0, []);
        try
        {
            var config = previous with
            {
                AbsoluteTolerance = input.AbsoluteTolerance, GrossTolerance = input.GrossTolerance,
                NumberSimilarityThreshold = input.NumberThreshold, SupplierSimilarityThreshold = input.SupplierThreshold,
                DateToleranceDays = input.DateToleranceDays, RequiredFields = Parts(input.RequiredFields),
                IgnoreInvoiceNumberCase = input.IgnoreNumberCase, NetPriceBeforeAdjustments = input.NetPriceBeforeAdjustments,
                TaxByRate = previous.TaxByRate.Where(x => !x.Value).ToImmutableDictionary()
                    .SetItems(Parts(input.RateCategories).Select(k => KeyValuePair.Create(k, true)))
            };
            return AdminResponse(await admin.SaveAsync(scopeId, Actor(user), input.Version, config, ct));
        }
        catch (ArgumentException)
        {
            return Results.Problem(statusCode: 400, title: "Некоректний поріг, допуск або назва поля.");
        }
    }
}
