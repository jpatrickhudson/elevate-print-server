using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text;

namespace Elevate.PrintAgent;

public sealed class DocumentPrinter(ILogger<DocumentPrinter> logger, HttpClient http, AgentConfiguration configuration)
{
    public async Task<int?> PrintAsync(string source, PrintJob job, CancellationToken cancellationToken)
    {
        if (!Path.GetExtension(source).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The workstation must send print-ready PDF data.");
        var printerUri = new Uri(configuration.PrinterUri);
        var httpUri = new UriBuilder(printerUri)
        {
            Scheme = printerUri.Scheme == "ipps" ? "https" : "http",
            Port = printerUri.IsDefaultPort ? (printerUri.Scheme == "ipps" ? 443 : 631) : printerUri.Port,
        }.Uri;
        var scaledPath = Path.Combine(Path.GetTempPath(), $"elevate-print-{Guid.NewGuid():N}.pdf");
        try
        {
            var fit = PdfPageScaler.CreatePrintableCopy(source, scaledPath, job.Options.PaperSize, job.Options.Orientation);
            logger.LogInformation("Prepared {Filename}: {Pages} PDF page(s), fitted to {Paper} with a {Margin:F2}-inch border ({Scale:P1} scale); printer scaling is also set to fit", job.OriginalFilename, fit.Pages, job.Options.PaperSize, fit.MarginInches, fit.SmallestScale);
            var pdf = await File.ReadAllBytesAsync(scaledPath, cancellationToken);
            var requestId = Random.Shared.Next(1, int.MaxValue);
            using var content = new ByteArrayContent(BuildIppJob(printerUri, job, requestId, pdf));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/ipp");
            using var response = await http.PostAsync(httpUri, content, cancellationToken);
            response.EnsureSuccessStatusCode();
            var ippReply = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (ippReply.Length < 8) throw new InvalidOperationException("The HP printer returned an incomplete IPP response.");
            var status = BinaryPrimitives.ReadUInt16BigEndian(ippReply.AsSpan(2, 2));
            if (status >= 0x0100) throw new InvalidOperationException($"The HP printer rejected the job (IPP status 0x{status:X4}).");
            logger.LogInformation("The HP printer accepted {Filename} directly over IPP", job.OriginalFilename);
            return null;
        }
        finally
        {
            try { File.Delete(scaledPath); } catch { /* best-effort cleanup */ }
        }
    }

    private static byte[] BuildIppJob(Uri printerUri, PrintJob job, int requestId, byte[] document)
    {
        using var stream = new MemoryStream();
        stream.Write([2, 0]); WriteUInt16(stream, 0x0002); WriteInt32(stream, requestId);
        stream.WriteByte(0x01);
        AddText(stream, 0x47, "attributes-charset", "utf-8");
        AddText(stream, 0x48, "attributes-natural-language", "en");
        AddText(stream, 0x45, "printer-uri", printerUri.ToString());
        AddText(stream, 0x42, "requesting-user-name", job.UserId);
        AddText(stream, 0x42, "job-name", job.OriginalFilename);
        AddText(stream, 0x49, "document-format", "application/pdf");
        stream.WriteByte(0x02);
        AddInteger(stream, "copies", Math.Clamp(job.Options.Copies, 1, 50));
        AddText(stream, 0x44, "sides", job.Options.Duplex switch { "long-edge" => "two-sided-long-edge", "short-edge" => "two-sided-short-edge", _ => "one-sided" });
        AddText(stream, 0x44, "print-color-mode", job.Options.Color == "grayscale" ? "monochrome" : "color");
        AddText(stream, 0x44, "media", MediaName(job.Options.PaperSize));
        AddInteger(stream, "orientation-requested", job.Options.Orientation == "landscape" ? 4 : 3, 0x23);
        AddText(stream, 0x44, "print-scaling", "fit");
        AddText(stream, 0x44, "multiple-document-handling", job.Options.Collate ? "separate-documents-collated-copies" : "separate-documents-uncollated-copies");
        stream.WriteByte(0x03);
        stream.Write(document);
        return stream.ToArray();
    }

    private static string MediaName(string value) => value switch
    {
        "legal" => "na_legal_8.5x14in",
        "a4" => "iso_a4_210x297mm",
        _ => "na_letter_8.5x11in",
    };

    private static void AddText(Stream stream, byte tag, string name, string value) => AddAttribute(stream, tag, name, Encoding.UTF8.GetBytes(value));
    private static void AddInteger(Stream stream, string name, int value, byte tag = 0x21)
    {
        var bytes = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); AddAttribute(stream, tag, name, bytes);
    }
    private static void AddAttribute(Stream stream, byte tag, string name, byte[] value)
    {
        stream.WriteByte(tag); var key = Encoding.UTF8.GetBytes(name); WriteUInt16(stream, (ushort)key.Length); stream.Write(key); WriteUInt16(stream, (ushort)value.Length); stream.Write(value);
    }
    private static void WriteUInt16(Stream stream, ushort value) { Span<byte> bytes = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(bytes, value); stream.Write(bytes); }
    private static void WriteInt32(Stream stream, int value) { Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); stream.Write(bytes); }
}
