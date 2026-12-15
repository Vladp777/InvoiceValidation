using InvoiceValidation.Application;
using InvoiceValidation.Contracts;
using Microsoft.AspNetCore.Http.Features;

namespace InvoiceValidation.Api;

internal static partial class ApiEndpoints
{
    private static async Task<IResult> Upload(Guid scopeId, HttpRequest request, ScopeAccess access,
        UploadDocumentHandler handler, CancellationToken ct)
    {
        var actor = Actor(request.HttpContext.User);
        if (!await access.AllowsAsync(actor, scopeId, Permission.Upload, ct))
            return Results.Problem(statusCode: 403);
        if (!Guid.TryParse(request.Headers["Idempotency-Key"], out var key) || key == Guid.Empty)
            return Results.Problem(statusCode: 400, title: "Потрібен Idempotency-Key у форматі UUID.");
        if (!request.HasFormContentType || request.ContentType?.StartsWith("multipart/form-data",
            StringComparison.OrdinalIgnoreCase) != true)
            return Results.Problem(statusCode: 415, title: "Очікується multipart/form-data.");

        const int maxRequest = UploadDocumentHandler.MaxBytes + 65536;
        if (request.ContentLength > maxRequest) return Results.Problem(statusCode: 413);
        var limit = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = maxRequest;
        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = maxRequest, ValueCountLimit = 2, ValueLengthLimit = 1024
            }, ct);
        }
        catch (InvalidDataException)
        {
            return Results.Problem(statusCode: 400, title: "Некоректна форма завантаження.");
        }
        catch (BadHttpRequestException ex)
        {
            return Results.Problem(statusCode: ex.StatusCode);
        }
        if (form.Files.Count != 1 || form.Files[0].Name != "file")
            return Results.Problem(statusCode: 400, title: "Додайте один файл у поле file.");
        var file = form.Files[0];
        if (file.Length > UploadDocumentHandler.MaxBytes) return Results.Problem(statusCode: 413);
        var bytes = new byte[(int)file.Length];
        await using (var stream = file.OpenReadStream())
            await stream.ReadExactlyAsync(bytes, ct);
        var result = await handler.HandleAsync(actor, new(scopeId, key, file.FileName, file.ContentType, bytes), ct);
        if (result.Registration is { } item)
            return Results.Accepted($"/api/scopes/{scopeId}/jobs/{item.JobId}",
                new UploadAcceptedDto(item.DocumentId, item.JobId));

        return result.Error switch
        {
            UploadError.StorageUnavailable => Results.Problem(statusCode: 503, title: "Не вдалося зберегти оригінал."),
            UploadError.Forbidden => Results.Problem(statusCode: 403),
            UploadError.Unsupported => Results.Problem(statusCode: 415, title: "Перевірте тип та розширення PDF, PNG або JPEG."),
            UploadError.TooLarge => Results.Problem(statusCode: 413, title: "Перевищено ліміт розміру зображення або файлу."),
            UploadError.TooManyPages => Results.Problem(statusCode: 422, title: "PDF має містити не більше 20 сторінок."),
            UploadError.MissingProfile => Results.Problem(statusCode: 409, title: "В області немає профілю правил."),
            UploadError.KeyConflict => Results.Problem(statusCode: 409, title: "Цей ключ уже використано для іншого файлу."),
            _ => Results.Problem(statusCode: 400, title: "Некоректна назва, пошкоджений або захищений файл.")
        };
    }

    private static async Task<IResult> Download(Guid scopeId, Guid documentId, HttpContext context,
        ScopeAccess access, IUploadStore store, CancellationToken ct)
    {
        var actor = Actor(context.User);
        if (!await access.AllowsAsync(actor, scopeId, Permission.ViewDocuments, ct))
            return Results.Problem(statusCode: 403);
        try
        {
            var file = await store.OriginalAsync(actor, scopeId, documentId, ct);
            if (file == null) return Results.Problem(statusCode: 404);
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["X-Content-SHA256"] = file.Hash;
            return Results.File(file.Content, file.MimeType, file.Name);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Results.Problem(statusCode: 503, title: "Оригінал недоступний або порушено його цілісність.");
        }
    }

    private static async Task<IResult> Validation(Guid scopeId, Guid documentId, HttpContext context,
        ScopeAccess access, IValidationReader reader, CancellationToken ct)
    {
        var actor = Actor(context.User);
        if (!await access.AllowsAsync(actor, scopeId, Permission.ViewDocuments, ct))
            return Results.Problem(statusCode: 403);
        var run = await reader.LatestAsync(actor, scopeId, documentId, ct);
        if (run == null) return Results.Problem(statusCode: 404);
        var checks = run.Results.Select(r => r.Check).OrderBy(c => c.RuleCode).ThenBy(c => c.FieldPath)
            .Select(c => new RuleResultDto(c.RuleCode, c.FieldPath, c.Outcome.ToString(), c.Severity.ToString(),
                c.Message, c.Actual, c.Expected, c.Delta, c.Tolerance)).ToArray();
        var candidates = run.Candidates.Where(c => c.OtherVersion.Document.ScopeId == scopeId)
            .Select(c => new CandidateDto(c.Id, c.OtherVersionId, c.OtherVersion.DocumentId, c.Decision.ToString(), c.IsCurrent,
                c.NumberDistance, c.NumberSimilarity, c.SupplierSimilarity)).ToArray();
        return Results.Ok(new ValidationReportDto(run.Id, run.VersionId, run.Version.VersionNo, run.ProfileId,
            run.Profile.VersionNo, run.Status.ToString(), run.SearchComplete,
            run.Version.ModelConfig == Infrastructure.SyntheticRecognizer.Model, checks, candidates));
    }

    private static async Task<IResult> Job(Guid scopeId, Guid jobId, HttpContext context,
        ScopeAccess access, IUploadStore store, CancellationToken ct)
    {
        var actor = Actor(context.User);
        if (!await access.AllowsAsync(actor, scopeId, Permission.ViewDocuments, ct))
            return Results.Problem(statusCode: 403);
        var job = await store.JobAsync(actor, scopeId, jobId, ct);
        return job == null ? Results.Problem(statusCode: 404) : Results.Ok(new JobStatusDto(
            job.Id, job.DocumentId, job.ProfileId, job.State.ToString(), job.Attempt, job.MaxAttempts,
            job.CreatedAt, job.FinishedAt, job.ErrorCode));
    }
}
