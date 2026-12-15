using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Entities;

public sealed class Document : BaseEntity
{
    private readonly List<InvoiceVersion> _versions = [];
    public Guid ScopeId { get; }
    public Guid CreatedBy { get; }
    public Guid IdempotencyKey { get; }
    public string FileKey { get; }
    public string OriginalName { get; }
    public string MimeType { get; }
    public long FileSize { get; }
    public string FileHash { get; }
    public IReadOnlyList<InvoiceVersion> Versions => _versions.OrderBy(v => v.VersionNo).ToList().AsReadOnly();
    public InvoiceVersion? CurrentVersion => _versions.SingleOrDefault(v => v.Id == CurrentVersionId);
    public Guid? CurrentVersionId { get; private set; }

    private Document() => FileKey = OriginalName = MimeType = FileHash = null!;

    public Document(Guid scopeId, Guid createdBy, Guid idempotencyKey, string fileKey,
        string originalName, string mimeType, long fileSize, string fileHash)
    {
        ScopeId = RequireId(scopeId);
        CreatedBy = RequireId(createdBy);
        IdempotencyKey = RequireId(idempotencyKey);
        FileKey = RequireText(fileKey);
        OriginalName = RequireText(originalName);
        MimeType = RequireText(mimeType);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fileSize);
        FileSize = fileSize;
        if (RequireText(fileHash).Length != 64 || !fileHash.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Expected a SHA-256 hex digest.", nameof(fileHash));
        FileHash = fileHash.ToLowerInvariant();
    }

    public InvoiceVersion AppendVersion(Guid? expectedCurrentId, InvoiceData data,
        InvoiceVersionSource source, string modelConfig, Guid? createdBy = null)
    {
        if (expectedCurrentId != CurrentVersionId || (CurrentVersionId.HasValue && CurrentVersion is null))
            throw new InvalidOperationException("The document version changed.");
        if (source == InvoiceVersionSource.ManualCorrection && (createdBy is null || CurrentVersion is null))
            throw new InvalidOperationException("Corrections require an author and an existing version.");
        if (createdBy == Guid.Empty || !Enum.IsDefined(source))
            throw new ArgumentException("Invalid version metadata.");

        var version = new InvoiceVersion(this, (CurrentVersion?.VersionNo ?? 0) + 1, data, source, modelConfig, createdBy);
        _versions.Add(version);
        CurrentVersionId = version.Id;
        return version;
    }
}
