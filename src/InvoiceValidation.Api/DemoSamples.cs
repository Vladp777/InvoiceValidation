using InvoiceValidation.Application;
using InvoiceValidation.Domain.Enums;
using InvoiceValidation.Infrastructure;

namespace InvoiceValidation.Api;

// Created only during initialization of the isolated, empty demo database.
// Never register this recognizer for regular uploads.
internal sealed class DemoSamples : IInvoiceRecognizer
{
    private readonly Dictionary<string, InvoiceValidation.Domain.Entities.InvoiceData> generated =
        Enumerable.Range(1, 50).Select(DemoInvoice.Create).ToDictionary(x => x.InvoiceNumber + ".pdf");

    public Task<RecognitionResult> RecognizeAsync(Original original, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!generated.TryGetValue(original.Name, out var data))
            throw new InvalidDataException("Unexpected demo file.");
        return Task.FromResult(new RecognitionResult(data, SyntheticRecognizer.Model));
    }

    public async Task LoadAsync(IServiceProvider services, Guid actor, Guid scopeId, CancellationToken ct)
    {
        var upload = services.GetRequiredService<UploadDocumentHandler>();
        var jobs = services.GetRequiredService<IUploadStore>();
        var processor = ActivatorUtilities.CreateInstance<JobProcessor>(services, this);
        foreach (var (name, sample) in generated)
        {
            var content = DemoInvoice.Pdf(sample);
            var command = new UploadDocument(scopeId, Guid.NewGuid(), name,
                "application/pdf", content);
            var result = await upload.HandleAsync(actor, command, ct);
            if (result.Registration is not { } registration)
                throw new InvalidOperationException($"Cannot register demo sample {name}: {result.Error}");
            await processor.ProcessNextAsync(scopeId, ct);
            var job = await jobs.JobAsync(actor, scopeId, registration.JobId, ct);
            if (job?.State != ProcessingJobStatus.Succeeded)
                throw new InvalidOperationException($"Cannot prepare demo sample {name}: {job?.ErrorCode}");
        }
    }
}
