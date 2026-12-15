using InvoiceValidation.Domain.Entities;

namespace InvoiceValidation.Application;

public sealed record RecognitionResult(InvoiceData Data, string ModelConfig);

public interface IInvoiceRecognizer
{
    Task<RecognitionResult> RecognizeAsync(Original original, CancellationToken ct);
}

public interface IJobProcessor
{
    Task<bool> ProcessNextAsync(Guid scopeId, CancellationToken ct);
}

public interface IValidationReader
{
    Task<ValidationRun?> LatestAsync(Guid actor, Guid scopeId, Guid documentId, CancellationToken ct);
}
