using System.Diagnostics;
using System.Text;
using InvoiceValidation.Application;
namespace InvoiceValidation.Infrastructure;

public sealed class LocalRecognizer : IInvoiceRecognizer
{
    public async Task<RecognitionResult> RecognizeAsync(Original original, CancellationToken ct)
    {
        var container = "iv-read-" + Guid.NewGuid().ToString("N");
        var info = new ProcessStartInfo("docker")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "run", "--rm", "--pull=never", "--name", container, "-i", "--network=none",
                "--read-only", "--tmpfs", "/tmp:rw,noexec,nosuid,size=128m", "--memory=768m", "--cpus=2",
                "--pids-limit=64", "--cap-drop=ALL", "--security-opt=no-new-privileges",
                "invoice-validation-ocr:v2", original.MimeType == "application/pdf" ? "pdf" : "image" }
        };
        using var process = Process.Start(info) ?? throw new IOException("Could not start OCR.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            await process.StandardInput.BaseStream.WriteAsync(original.Content, ct);
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct);
            await errors;
            if (process.ExitCode != 0) throw new IOException("Local recognition failed.");
            return Parse(await output);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                using var cleanup = Process.Start(new ProcessStartInfo("docker")
                    { ArgumentList = { "rm", "-f", container }, CreateNoWindow = true, UseShellExecute = false });
                if (cleanup != null) await cleanup.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    public static RecognitionResult Parse(string text)
    {
        int split = text.IndexOf('\0');
        return split < 0 ? InvoiceTextParser.Parse(text) : InvoiceTextParser.Parse(text[..split], text[(split+1)..]);
    }
}
