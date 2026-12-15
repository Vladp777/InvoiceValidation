using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Entities;

public sealed class Scope(string name) : BaseEntity
{
    public string Name { get; } = RequireText(name);
}

public sealed record UserScopeRole
{
    public Guid UserId { get; }
    public Guid ScopeId { get; }
    public UserRole Role { get; }

    public UserScopeRole(Guid userId, Guid scopeId, UserRole role)
    {
        if (userId == Guid.Empty || scopeId == Guid.Empty || !Enum.IsDefined(role))
            throw new ArgumentException("Invalid role assignment.");
        UserId = userId;
        ScopeId = scopeId;
        Role = role;
    }
}

public sealed class AuditEvent(Guid scopeId, string eventType, string payload) : BaseEntity
{
    public Guid ScopeId { get; } = RequireId(scopeId);
    public Guid? DocumentId { get; init; }
    public Guid? ActorId { get; init; }
    public string EventType { get; } = RequireText(eventType);
    public string Payload { get; } = RequireText(payload);
}

