using InvoiceValidation.Application;
using SkiaSharp;
using UglyToad.PdfPig;

namespace InvoiceValidation.Infrastructure;

public sealed class FileInspector : IFileInspector
{
    public UploadError Inspect(string mimeType, byte[] content)
    {
        if (mimeType == "application/pdf")
        {
            if (!content.AsSpan().StartsWith("%PDF-"u8)) return UploadError.Unsupported;
            try
            {
                using var pdf = PdfDocument.Open(content, new ParsingOptions { UseLenientParsing = false });
                if (pdf.IsEncrypted || pdf.NumberOfPages < 1) return UploadError.Invalid;
                return pdf.NumberOfPages > UploadDocumentHandler.MaxPages ? UploadError.TooManyPages : UploadError.None;
            }
            catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
            {
                // Malformed and password-protected PDFs can fail before the catalog opens.
                return UploadError.Invalid;
            }
        }

        using var stream = new MemoryStream(content, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec == null) return UploadError.Invalid;
        if ((mimeType, codec.EncodedFormat) is not (("image/jpeg", SKEncodedImageFormat.Jpeg)
            or ("image/png", SKEncodedImageFormat.Png))) return UploadError.Unsupported;
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0 || codec.FrameCount > 1) return UploadError.Invalid;
        if ((long)info.Width * info.Height > 40_000_000) return UploadError.TooLarge;
        using var bitmap = new SKBitmap();
        if (!bitmap.TryAllocPixels(info.WithColorType(SKColorType.Bgra8888).WithAlphaType(SKAlphaType.Premul)))
            return UploadError.Invalid;
        return codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success
            ? UploadError.None : UploadError.Invalid;
    }
}
