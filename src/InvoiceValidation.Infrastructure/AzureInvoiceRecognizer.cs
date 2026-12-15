using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using InvoiceValidation.Application;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Infrastructure;

public sealed class AzureInvoiceRecognizer(HttpClient client, Uri endpoint, string secret) : IInvoiceRecognizer
{
    private const string Model = "prebuilt-invoice";
    private const string Version = "2024-11-30";

    public async Task<RecognitionResult> RecognizeAsync(Original original, CancellationToken ct)
    {
        if (endpoint.Scheme != Uri.UriSchemeHttps || !endpoint.Host.EndsWith(".cognitiveservices.azure.com",
                StringComparison.OrdinalIgnoreCase) || !endpoint.IsDefaultPort || endpoint.UserInfo.Length != 0)
            throw new InvalidOperationException("Unexpected Document Intelligence endpoint.");
        var path = new Uri(endpoint, $"/documentintelligence/documentModels/{Model}:analyze?api-version={Version}");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(original.Content) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(original.MimeType);
        request.Headers.Add("Ocp-Apim-Subscription-Key", secret);
        using var start = await client.SendAsync(request, ct);
        start.EnsureSuccessStatusCode();
        if (start.StatusCode != HttpStatusCode.Accepted || !start.Headers.TryGetValues("Operation-Location", out var locations))
            throw new InvalidDataException("Analysis was not accepted.");
        var operation = new Uri(locations.Single());
        if (operation.Scheme != endpoint.Scheme || operation.Authority != endpoint.Authority || operation.UserInfo.Length != 0)
            throw new InvalidOperationException("Unexpected operation endpoint.");
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            using var poll = new HttpRequestMessage(HttpMethod.Get, operation);
            poll.Headers.Add("Ocp-Apim-Subscription-Key", secret);
            using var response = await client.SendAsync(poll, ct);
            response.EnsureSuccessStatusCode();
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
            switch (json?["status"]?.ToString())
            {
                case "running": case "notStarted": continue;
                case "succeeded": return Map(json["analyzeResult"]!);
                default: throw new InvalidDataException("Document analysis failed.");
            }
        }
    }

    private static string? Layout(JsonNode result)
    {
        if (result["pages"] is not JsonArray pages) return null;
        var output = new System.Text.StringBuilder();
        var count = 0;
        foreach (var page in pages)
        {
            output.AppendLine("level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext");
            if (page?["words"] is not JsonArray words) continue;
            var scale = page["unit"]?.ToString() == "inch" ? 300d : 1d;
            foreach (var word in words)
            {
                var token = word?["content"]?.ToString();
                if (string.IsNullOrWhiteSpace(token) || token.Length > 48 || token.IndexOfAny(['\t','\r','\n']) >= 0 ||
                    word?["polygon"] is not JsonArray { Count: 8 } poly) continue;
                var points = poly.Select(v => double.TryParse(v?.ToString(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var x) ? x * scale : double.NaN).ToArray();
                if (points.Any(x => !double.IsFinite(x) || x < 0 || x > 100000)) continue;
                var xs = points.Where((_, i) => i % 2 == 0);
                var ys = points.Where((_, i) => i % 2 == 1);
                var left = (int)Math.Floor(xs.Min());
                var top = (int)Math.Floor(ys.Min());
                var width = (int)Math.Ceiling(xs.Max()) - left;
                var height = (int)Math.Ceiling(ys.Max()) - top;
                if (width <= 0 || height <= 0) continue;
                if (++count > 10000) return null;
                output.AppendLine($"5\t1\t1\t1\t1\t{count}\t{left}\t{top}\t{width}\t{height}\t0\t{token}");
            }
        }
        return count == 0 ? null : output.ToString();
    }

    public static RecognitionResult Map(JsonNode result)
    {
        var docs = result["documents"]?.AsArray();
        if (docs?.Count != 1) throw new InvalidDataException("One invoice required.");
        var fields = docs[0]!["fields"]!.AsObject();
        var evidence = new List<ExtractedField> { new("RecognitionPayload", FieldState.Available)
            { RawValue = result.ToJsonString() } };
        var currencies = new HashSet<string>();
        decimal? Number(JsonNode? node) => decimal.TryParse(node?.ToString(), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var n) ? n : null;
        JsonNode? Record(string field, string path, string kind)
        {
            var f = fields[field];
            if (f == null) return null;
            var value = f[kind];
            var region = f["boundingRegions"]?.AsArray().FirstOrDefault();
            evidence.Add(new(path, value == null ? FieldState.Unrecognized : FieldState.Available)
            {
                RawValue = f["content"]?.ToString(), Confidence = Number(f["confidence"]),
                Page = region?["pageNumber"]?.GetValue<int>(), Location = region?["polygon"]?.ToJsonString()
            });
            return value;
        }
        string? Text(string field, string path) => Record(field, path, "valueString")?.ToString();
        string? Party(string field, string path) =>
            Text(field, path) is { } value ? string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) : null;
        decimal? Amount(string field, string path)
        {
            var currency = Record(field, path, "valueCurrency");
            if (currency?["currencyCode"]?.ToString() is { Length: 3 } code) currencies.Add(code);
            return Number(currency?["amount"]);
        }
        DateOnly? Date(string field, string path) =>
            DateOnly.TryParseExact(Record(field, path, "valueDate")?.ToString(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
        var lines = new List<InvoiceLine>();
        foreach (var item in fields["Items"]?["valueArray"]?.AsArray() ?? new JsonArray())
        {
            var row = item?["valueObject"];
            if (row == null) continue;
            lines.Add(new(lines.Count + 1)
            {
                Description = row["Description"]?["valueString"]?.ToString(),
                Quantity = Number(row["Quantity"]?["valueNumber"]),
                Price = Number(row["UnitPrice"]?["valueCurrency"]?["amount"]),
                Net = Number(row["Amount"]?["valueCurrency"]?["amount"]),
                Tax = Number(row["Tax"]?["valueCurrency"]?["amount"])
            });
        }
        var text = result["content"]?.ToString() ?? "";
        if (text.Length > 0) evidence.Add(new("RecognitionText", FieldState.Available) { RawValue = text });
        if (Layout(result) is { } layout) evidence.Add(new("RecognitionLayout", FieldState.Available) { RawValue = layout });
        var data = new InvoiceData
        {
            InvoiceNumber = Text("InvoiceId", "InvoiceNumber"), InvoiceDate = Date("InvoiceDate", "InvoiceDate"),
            ServiceFrom = Date("ServiceStartDate", "ServiceFrom"), ServiceTo = Date("ServiceEndDate", "ServiceTo"),
            SupplierName = Party("VendorName", "SupplierName"), SupplierTaxId = Text("VendorTaxId", "SupplierTaxId"),
            BuyerName = Party("CustomerName", "BuyerName"), BuyerTaxId = Text("CustomerTaxId", "BuyerTaxId"),
            SupplierAddress = fields["VendorAddress"]?["content"]?.ToString(),
            BuyerAddress = fields["CustomerAddress"]?["content"]?.ToString(),
            DocumentType = InvoiceTextParser.Parse(text).Data.DocumentType,
            Net = Amount("SubTotal", "Net"), Tax = Amount("TotalTax", "Tax"),
            Gross = Amount("InvoiceTotal", "Gross"), Payable = Amount("AmountDue", "Payable"),
            Allowance = Amount("TotalDiscount", "Allowance"),
            Currency = currencies.Count == 1 ? currencies.Single() : null,
            Lines = lines, Fields = evidence
        };
        return new(data, $"azure-{Model}-{Version}");
    }
}


