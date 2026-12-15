using System.Security.Claims;
using InvoiceValidation.Application;
using InvoiceValidation.Contracts;
using InvoiceValidation.Domain.Enums;
using InvoiceValidation.Infrastructure;

namespace InvoiceValidation.Api;

internal static partial class ApiEndpoints
{
    private static void MapWorkspace(RouteGroupBuilder api)
    {
        var area = api.MapGroup("/scopes/{scopeId:guid}");
        area.MapGet("/documents", Search);
        area.MapGet("/documents/{documentId:guid}/history", History);
        area.MapPost("/documents/{documentId:guid}/corrections", Correct);
        area.MapPost("/jobs/{jobId:guid}/retry", Retry);
        area.MapGet("/profile", Profile);
        area.MapPost("/profile", ReviseProfile);
        area.MapGet("/members", Members);
        area.MapPost("/members", Grant);
        area.MapPost("/members/revoke", Revoke);
    }

    private static async Task<IResult> Search(Guid scopeId, string? number, string? supplier, DateOnly? from,
        DateOnly? to, string? state, int? page, ClaimsPrincipal user, ScopeAccess access, WorkspaceQueries queries,
        CancellationToken ct)
    {
        if (!await access.AllowsAsync(Actor(user), scopeId, Permission.ViewDocuments, ct))
            return Results.Problem(statusCode: 403);
        ProcessingJobStatus? filter = null;
        if (!string.IsNullOrEmpty(state))
        {
            if (!Enum.TryParse<ProcessingJobStatus>(state, out var value) || !Enum.IsDefined(value))
                return Results.Problem(statusCode: 400);
            filter = value;
        }
        if (page is < 1 or > 1000000 || from > to) return Results.Problem(statusCode: 400);
        var (items, total) = await queries.SearchAsync(scopeId, number, supplier, from, to, filter, page ?? 1, InvoicePage.PageSize, ct);
        return Results.Ok(new InvoicePage(items.Select(i => new InvoiceRow(i.Id, i.Name, i.Created, i.Number,
            i.Supplier, i.Date, i.Gross, i.Currency, i.JobId, i.State?.ToString(), i.Status?.ToString())).ToArray(), total));
    }

    private static async Task<IResult> History(Guid scopeId, Guid documentId, ClaimsPrincipal user,
        ScopeAccess access, WorkspaceQueries queries, CancellationToken ct)
    {
        if (!await access.AllowsAsync(Actor(user), scopeId, Permission.ViewDocuments, ct))
            return Results.Problem(statusCode: 403);
        var doc = await queries.DocumentAsync(scopeId, documentId, ct);
        if (doc == null) return Results.Problem(statusCode: 404);
        var jobs = await queries.JobsAsync(scopeId, documentId, ct);
        return Results.Ok(new HistoryDto(doc.Versions.Reverse().Select(v => new VersionDto(v.Id, v.VersionNo,
            v.CreatedAt, v.Source.ToString(), v.CreatedBy, v.Data.ToForm(),
            v.Data.Fields.Where(f => f.FieldPath is not ("RecognitionPayload" or "RecognitionText" or "RecognitionLayout")).Select(f => new FieldDto(f.FieldPath, f.State.ToString(), f.RawValue, f.Confidence)).ToArray(),
            v.Source == InvoiceVersionSource.Recognition && v.Id == doc.CurrentVersionId
                ? OcrCorrection.Propose(v.Data).Select(s => new SuggestionDto(s.Path, s.Raw, s.Value, s.Score, s.Reason)).ToArray()
                : [])).ToArray(),
            jobs.Select(j => new JobEventDto(j.Id, j.State.ToString(), j.Attempt, j.CreatedAt, j.ErrorCode)).ToArray()));
    }

    private static async Task<IResult> Correct(Guid scopeId, Guid documentId, CorrectionDto request,
        ClaimsPrincipal user, IRevisionStore store, CancellationToken ct)
    {
        if (request.Invoice == null) return Results.Problem(statusCode: 400);
        try
        {
            var result = await store.ChangeAsync(Actor(user), scopeId, new(documentId, request.ExpectedVersionId,
                request.Invoice.ToData(), request.Invoice.ConfirmSupplierTaxId), ct);
            return JobResponse(scopeId, result);
        }
        catch (ArgumentException)
        {
            return Results.Problem(statusCode: 400, title: "Перевірте валюту, суми, ставку та номери позицій.");
        }
    }

    private static async Task<IResult> Retry(Guid scopeId, Guid jobId, ClaimsPrincipal user,
        IRevisionStore store, CancellationToken ct) =>
        JobResponse(scopeId, await store.RetryAsync(Actor(user), scopeId, jobId, ct));

    private static IResult JobResponse(Guid scopeId, JobAction result) => result.JobId is { } id
        ? Results.Accepted($"/api/scopes/{scopeId}/jobs/{id}", new { jobId = id })
        : result.Status == OperationStatus.Conflict
            ? Results.Problem(statusCode: 409, title: "Версія або стан завдання змінилися. Оновіть дані.")
            : Problem(result.Status);
}
