using System.Security.Cryptography;
using InvoiceValidation.Application;
using InvoiceValidation.Domain.Entities;
using Microsoft.Extensions.Configuration;

namespace InvoiceValidation.Infrastructure;

public sealed class LocalOriginals(IConfiguration configuration)
{
    private readonly string _root = Path.GetFullPath(configuration["Storage:Root"] ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InvoiceValidation", "originals"));

    private string Location(string key)
    {
        if (!Guid.TryParseExact(key, "N", out var id)) throw new InvalidDataException("Invalid storage key.");
        return Path.Combine(_root, id.ToString("N"));
    }

    public async Task WriteAsync(string key, byte[] content, CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        var path = Location(key);
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        try
        {
            await using (file)
                await file.WriteAsync(content, ct);
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    public async Task<Original> ReadAsync(Document document, CancellationToken ct)
    {
        var path = Location(document.FileKey);
        if (document.FileSize is <= 0 or > UploadDocumentHandler.MaxBytes ||
            new FileInfo(path).Length != document.FileSize)
            throw new InvalidDataException("Unexpected original length.");
        var bytes = await File.ReadAllBytesAsync(path, ct);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != document.FileHash)
            throw new InvalidDataException("Original integrity check failed.");
        return new Original(document.OriginalName, document.MimeType, document.FileHash, bytes);
    }
}
