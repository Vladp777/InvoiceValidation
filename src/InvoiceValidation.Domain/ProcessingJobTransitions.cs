using InvoiceValidation.Domain.Enums;
using static InvoiceValidation.Domain.Enums.ProcessingJobStatus;

namespace InvoiceValidation.Domain;

public static class ProcessingJobTransitions
{
    // Only the state graph. Ownership and retry limits must be checked separately.
    public static bool Allows(ProcessingJobStatus current, ProcessingJobStatus next) =>
        (current, next) is (Queued, Running) or (Running, Queued or Succeeded or Failed);
}
