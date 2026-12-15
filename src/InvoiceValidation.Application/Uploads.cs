using System.Security.Cryptography;
using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Application;

public sealed record UploadDocument(Guid ScopeId, Guid Key, string Name, string MimeType, byte[] Content);
public sealed record Registration(Guid DocumentId, Guid JobId);
public sealed record JobDetails(Guid Id, Guid DocumentId, Guid ProfileId, ProcessingJobStatus State,
    int Attempt, int MaxAttempts, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt, string? ErrorCode);
public sealed record Original(string Name, string MimeType, string Hash, byte[] Content);

public enum UploadError { None, Forbidden, Invalid, TooLarge, Unsupported, TooManyPages, KeyConflict, MissingProfile, StorageUnavailable }
public sealed record UploadResult(UploadError Error, Registration? Registration = null);

public interface IFileInspector
{
    UploadError Inspect(string mimeType, byte[] content);
}

public interface IUploadStore
{
    Task<UploadResult> RegisterAsync(Guid actor, UploadDocument command, string hash, CancellationToken ct);
    Task<JobDetails?> JobAsync(Guid actor, Guid scopeId, Guid jobId, CancellationToken ct);
    Task<Original?> OriginalAsync(Guid actor, Guid scopeId, Guid documentId, CancellationToken ct);
}

public sealed class UploadDocumentHandler(ScopeAccess access, IFileInspector inspector, IUploadStore store)
{
    public const int MaxBytes = 20 * 1024 * 1024;
    public const int MaxPages = 20;

    public async Task<UploadResult> HandleAsync(Guid actor, UploadDocument command, CancellationToken ct)
    {
        if (!await access.AllowsAsync(actor, command.ScopeId, Permission.Upload, ct))
            return new(UploadError.Forbidden);
        if (command.Content.Length > MaxBytes) return new(UploadError.TooLarge);
        if (command.Key == Guid.Empty || command.Content.Length == 0 ||
            string.IsNullOrWhiteSpace(command.Name) || command.Name.Length > 255 ||
            command.Name.IndexOfAny(['/', '\\', ':']) >= 0 || command.Name.Any(char.IsControl))
            return new(UploadError.Invalid);

        var mime = Path.GetExtension(command.Name).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => null
        };
        if (mime == null || !string.Equals(mime, command.MimeType, StringComparison.OrdinalIgnoreCase))
            return new(UploadError.Unsupported);
        ct.ThrowIfCancellationRequested();
        var error = inspector.Inspect(mime, command.Content);
        if (error != UploadError.None) return new(error);
        var hash = Convert.ToHexStringLower(SHA256.HashData(command.Content));
        return await store.RegisterAsync(actor, command with { MimeType = mime }, hash, ct);
    }
}
