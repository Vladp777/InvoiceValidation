using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using InvoiceValidation.Application;
using InvoiceValidation.Contracts;
using InvoiceValidation.Domain.Enums;
using InvoiceValidation.Infrastructure;
using Microsoft.AspNetCore.Identity;

namespace InvoiceValidation.Api;

internal static partial class ApiEndpoints
{
    public static void AddSessions(this IServiceCollection services)
    {
        services.Configure<IdentityOptions>(options =>
        {
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
        });
        new IdentityBuilder(typeof(AppUser), services).AddSignInManager();
        services.AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, options =>
            {
                options.Cookie.Name = "__Host-InvoiceValidation";
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.Path = "/";
                options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
                options.SlidingExpiration = false;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
                options.Events.OnValidatePrincipal = async context =>
                {
                    var signIn = context.HttpContext.RequestServices.GetRequiredService<SignInManager<AppUser>>();
                    var user = await signIn.ValidateSecurityStampAsync(context.Principal);
                    if (user is not { Active: true } || await signIn.UserManager.IsLockedOutAsync(user))
                        context.RejectPrincipal();
                };
            });
        services.AddAuthorization();
        services.AddScoped<IScopeStore, ScopeStore>();
        services.AddScoped<IRevisionStore, RevisionStore>();
        services.AddScoped<Administration>();
        services.AddScoped<WorkspaceQueries>();
        services.AddScoped<ScopeAccess>();
        services.AddScoped<GetDocumentHandler>();
        services.AddScoped<UploadDocumentHandler>();
        services.AddScoped<IUploadStore, UploadStore>();
        services.AddScoped<IValidationReader, ValidationReader>();
        services.AddSingleton<IFileInspector, FileInspector>();
        services.AddSingleton<LocalOriginals>();
        services.AddScoped<DecideDuplicateHandler>();
    }

    public static void MapInvoiceApi(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        MapWorkspace(api);
        api.MapPost("/auth/login", Login).AllowAnonymous();
        api.MapPost("/auth/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(IdentityConstants.ApplicationScheme);
            return Results.NoContent();
        });
        api.MapGet("/auth/me", Session);
        api.MapPost("/scopes/{scopeId:guid}/documents", Upload);
        api.MapGet("/scopes/{scopeId:guid}/documents/{documentId:guid}/original", Download);
        api.MapGet("/scopes/{scopeId:guid}/jobs/{jobId:guid}", Job);
        api.MapGet("/scopes/{scopeId:guid}/documents/{documentId:guid}/validation", Validation);
        api.MapGet("/scopes/{scopeId:guid}/documents/{documentId:guid}", Document);
        api.MapPost("/scopes/{scopeId:guid}/duplicates/{candidateId:guid}/decision", Decide);
    }

    private static Guid Actor(ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static async Task<IResult> Login(LoginRequest request, SignInManager<AppUser> signIn)
    {
        if (string.IsNullOrWhiteSpace(request.UserName) || request.UserName.Length > 256 ||
            string.IsNullOrEmpty(request.Password) || request.Password.Length > 1024)
            return Results.Problem(statusCode: 400, title: "Некоректні дані входу.");

        var user = await signIn.UserManager.FindByNameAsync(request.UserName);
        if (user is not { Active: true, TwoFactorEnabled: false } ||
            !(await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true)).Succeeded)
            return Results.Problem(statusCode: 401, title: "Вхід не виконано.");

        await signIn.SignInAsync(user, isPersistent: false);
        return Results.NoContent();
    }

    private static async Task<SessionDto> Session(ClaimsPrincipal user, IScopeStore store, CancellationToken ct)
    {
        var actor = Actor(user);
        var grants = await store.MembershipsAsync(actor, ct);
        var scopes = grants.GroupBy(g => (g.ScopeId, g.ScopeName)).Select(group =>
        {
            var roles = group.Select(g => g.Role).ToArray();
            var permissions = Enum.GetValues<Permission>()
                .Where(p => roles.Any(role => ScopePermissions.Allows(role, p)));
            return new ScopeDto(group.Key.ScopeId, group.Key.ScopeName,
                roles.Select(r => r.ToString()).ToArray(), permissions.Select(p => p.ToString()).ToArray());
        });
        return new SessionDto(actor, user.Identity!.Name!, scopes.ToArray());
    }

    private static async Task<IResult> Document(Guid scopeId, Guid documentId, ClaimsPrincipal user,
        GetDocumentHandler handler, CancellationToken ct)
    {
        var (status, item) = await handler.HandleAsync(Actor(user), new(scopeId, documentId), ct);
        return item == null ? Problem(status) :
            Results.Ok(new DocumentDto(item.Id, item.OriginalName, item.CreatedAt, item.CurrentVersionId));
    }

    private static async Task<IResult> Decide(Guid scopeId, Guid candidateId, DuplicateDecisionRequest request,
        ClaimsPrincipal user, DecideDuplicateHandler handler, CancellationToken ct)
    {
        var decision = request.Decision switch
        {
            "Confirmed" => DuplicateDecision.Confirmed,
            "Dismissed" => DuplicateDecision.Dismissed,
            _ => DuplicateDecision.Pending
        };
        var result = await handler.HandleAsync(Actor(user), new(scopeId, candidateId, decision), ct);
        return result == OperationStatus.Success ? Results.NoContent() : Problem(result);
    }

    private static IResult Problem(OperationStatus status) => status switch
    {
        OperationStatus.Forbidden => Results.Problem(statusCode: 403),
        OperationStatus.NotFound => Results.Problem(statusCode: 404),
        OperationStatus.Conflict => Results.Problem(statusCode: 409, title: "Кандидат застарів або вже розглянутий."),
        OperationStatus.Invalid => Results.Problem(statusCode: 400, title: "Очікується Confirmed або Dismissed."),
        _ => Results.Problem(statusCode: 500)
    };
}
