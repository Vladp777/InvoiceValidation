using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Application;

public enum Permission
{
    Upload, ViewDocuments, Correct, Revalidate, DecideDuplicate, RetryProcessing, ManageProfiles, ManageAccess
}

public static class ScopePermissions
{
    public static bool Allows(UserRole role, Permission permission) => permission switch
    {
        Permission.Upload or Permission.ViewDocuments or Permission.RetryProcessing =>
            role is UserRole.Operator or UserRole.Controller,
        Permission.Correct or Permission.Revalidate or Permission.DecideDuplicate => role == UserRole.Controller,
        Permission.ManageProfiles or Permission.ManageAccess => role == UserRole.Administrator,
        _ => false
    };
}

public sealed record Membership(Guid ScopeId, string ScopeName, UserRole Role);
public sealed record DocumentSummary(Guid Id, string OriginalName, DateTimeOffset CreatedAt, Guid? CurrentVersionId);
public sealed record GetDocument(Guid ScopeId, Guid DocumentId);
public sealed record DecideDuplicate(Guid ScopeId, Guid CandidateId, DuplicateDecision Decision);
public enum OperationStatus { Success, Forbidden, NotFound, Conflict, Invalid }

public interface IScopeStore
{
    Task<Membership[]> MembershipsAsync(Guid actor, CancellationToken ct);
    Task<UserRole[]> RolesAsync(Guid actor, Guid scope, CancellationToken ct);
    Task<DocumentSummary?> DocumentAsync(Guid actor, GetDocument query, CancellationToken ct);
    Task<OperationStatus> DecideAsync(Guid actor, DecideDuplicate command, CancellationToken ct);
}

public sealed class ScopeAccess(IScopeStore store)
{
    public async Task<bool> AllowsAsync(Guid actor, Guid scope, Permission permission, CancellationToken ct) =>
        (await store.RolesAsync(actor, scope, ct)).Any(role => ScopePermissions.Allows(role, permission));
}

public sealed class GetDocumentHandler(ScopeAccess access, IScopeStore store)
{
    public async Task<(OperationStatus Status, DocumentSummary? Document)> HandleAsync(
        Guid actor, GetDocument query, CancellationToken ct)
    {
        if (!await access.AllowsAsync(actor, query.ScopeId, Permission.ViewDocuments, ct))
            return (OperationStatus.Forbidden, null);
        var document = await store.DocumentAsync(actor, query, ct);
        return (document == null ? OperationStatus.NotFound : OperationStatus.Success, document);
    }
}

public sealed class DecideDuplicateHandler(ScopeAccess access, IScopeStore store)
{
    public async Task<OperationStatus> HandleAsync(Guid actor, DecideDuplicate command, CancellationToken ct)
    {
        if (!await access.AllowsAsync(actor, command.ScopeId, Permission.DecideDuplicate, ct))
            return OperationStatus.Forbidden;
        if (command.Decision is not (DuplicateDecision.Confirmed or DuplicateDecision.Dismissed))
            return OperationStatus.Invalid;
        return await store.DecideAsync(actor, command, ct);
    }
}
