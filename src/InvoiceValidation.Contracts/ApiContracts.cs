namespace InvoiceValidation.Contracts;

public sealed class LoginRequest
{
    public required string UserName { get; init; }
    public required string Password { get; init; }
}

public sealed record ScopeDto(Guid Id, string Name, string[] Roles, string[] Permissions);
public sealed record SessionDto(Guid UserId, string UserName, ScopeDto[] Scopes);
public sealed record DocumentDto(Guid Id, string OriginalName, DateTimeOffset CreatedAt, Guid? CurrentVersionId);
public sealed record DuplicateDecisionRequest(string Decision);
