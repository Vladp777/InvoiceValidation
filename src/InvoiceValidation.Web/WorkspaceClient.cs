using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InvoiceValidation.Contracts;

namespace InvoiceValidation.Web;

public sealed class WorkspaceClient(HttpClient http)
{
    public event Action? SessionEnded;
    public Task<T?> Get<T>(string path, CancellationToken ct = default) => Send<T>(HttpMethod.Get, path, null, ct);
    public Task<T?> Post<T>(string path, object? body = null) =>
        Send<T>(HttpMethod.Post, path, body is HttpContent content ? content :
            body == null ? null : JsonContent.Create(body, body.GetType()), default);
    public Task Post(string path, object? body = null) => Post<JsonElement>(path, body);

    public Task<UploadAcceptedDto?> Upload(string path, Guid key, MultipartFormDataContent form) =>
        Send<UploadAcceptedDto>(HttpMethod.Post, path, form, default, key);

    private async Task<T?> Send<T>(HttpMethod method, string path, HttpContent? body, CancellationToken ct, Guid? key = null)
    {
        using var request = new HttpRequestMessage(method, "api/" + path) { Content = body };
        request.Headers.Add("X-Invoice-Request", "1");
        if (key != null) request.Headers.Add("Idempotency-Key", key.ToString());
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NoContent) return default;
        if (response.IsSuccessStatusCode) return await response.Content.ReadFromJsonAsync<T>(ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) SessionEnded?.Invoke();
        if (response.StatusCode == HttpStatusCode.NotFound && method == HttpMethod.Get) return default;
        var title = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Перевірте логін і пароль або увійдіть знову.",
            HttpStatusCode.Forbidden => "У цій області у вас немає дозволу на дію.",
            HttpStatusCode.RequestEntityTooLarge => "Файл перевищує 20 МіБ.",
            _ => "Не вдалося виконати запит."
        };
        try
        {
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (json.TryGetProperty("title", out var value) && value.GetString() is { } text && text.Any(c => c > 127))
                title = text;
        }
        catch (JsonException) { }
        throw new InvalidOperationException(title);
    }

    public static string Label(string? value) => value switch
    {
        "Queued" => "У черзі", "Running" => "Обробка", "Succeeded" => "Завершено", "Failed" => "Збій",
        "Passed" or "Pass" => "Узгоджено", "Fail" => "Порушення", "Unknown" => "Бракує даних",
        "Warnings" => "Застереження", "NeedsCorrection" => "Виправити", "InsufficientData" => "Бракує даних",
        "NotApplicable" => "Не застосовано", "DuplicateReview" => "Можливий дублікат",
        "Pending" => "На розгляді", "Confirmed" => "Підтверджено", "Dismissed" => "Відхилено",
        "Operator" => "Оператор", "Controller" => "Контролер", "Administrator" => "Адміністратор",
        "Recognition" => "Розпізнавання", "ManualCorrection" => "Виправлення",
        "Available" => "Зчитано", "Missing" => "Відсутнє", "Unrecognized" => "Не розпізнано",
        "InvalidFormat" => "Хибний формат", "ConfirmedAbsent" => "Відсутність підтверджено",
        _ => value ?? "—"
    };
}
