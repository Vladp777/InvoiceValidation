namespace InvoiceValidation.Contracts;

public sealed record UploadAcceptedDto(Guid DocumentId, Guid JobId);
public sealed record JobStatusDto(Guid Id, Guid DocumentId, Guid ProfileId, string State,
    int Attempt, int MaxAttempts, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt, string? ErrorCode);
