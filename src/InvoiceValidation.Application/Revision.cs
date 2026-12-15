using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Application;

public sealed record ChangeInvoice(Guid DocumentId, Guid ExpectedVersionId, InvoiceData Data, bool ConfirmSupplierId);
public sealed record JobAction(OperationStatus Status, Guid? JobId = null);

public interface IRevisionStore
{
    Task<JobAction> ChangeAsync(Guid actor, Guid scope, ChangeInvoice command, CancellationToken ct);
    Task<JobAction> RetryAsync(Guid actor, Guid scope, Guid jobId, CancellationToken ct);
}
