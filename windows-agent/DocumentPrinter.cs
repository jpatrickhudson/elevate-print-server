using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text;

namespace Elevate.PrintAgent;

/// <summary>
/// Sends the original PDF to the printer using its native IPP interface. This avoids
/// rasterizing PDF pages and avoids the Windows print driver's page-layout conversion.
/// </summary>
public sealed class DocumentPrinter(
    ILogger<DocumentPrinter> logger,
    AgentConfiguration configuration,
    HttpClient http)
{
    public async Task<int?> PrintAsync(string source, PrintJob job, CancellationToken cancellationToken)
    {
        if (!Path.GetExtension(source).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The workstation must send print-ready PDF data.");

        var printerUri = new Uri(configuration.PrinterUri, UriKind.Absolute);
        var endpoint = ToHttpEndpoint(printerUri);
        var pdf = await File.ReadAllBytesAsync(source, cancellationToken);
        if (pdf.Length == 0)
            throw new InvalidOperationException("The print job contains an empty PDF.");

        var ippHeader = BuildPrintJobHeader(printerUri, job);
        var requestBody = new byte[checked(ippHeader.Length + pdf.Length)];
        Buffer.BlockCopy(ippHeader, 0, requestBody, 0, ippHeader.Length);
        Buffer.BlockCopy(pdf, 0, requestBody, ippHeader.Length, pdf.Length);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(requestBody),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/ipp");

        logger.LogInformation(
            "Sending original PDF {Filename} ({Bytes} bytes) to printer at {PrinterUri} using native IPP",
            job.OriginalFilename, pdf.Length, configuration.PrinterUri);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var responseBody = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"The printer returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}) for the IPP print request.");

        if (responseBody.Length < 8)
            throw new InvalidOperationException("The printer accepted the HTTP request but returned an incomplete IPP response.");

        var ippStatus = BinaryPrimitives.ReadUInt16BigEndian(responseBody.AsSpan(2, 2));
        if (ippStatus >= 0x0100)
            throw new InvalidOperationException($"The printer rejected the IPP print request (status 0x{ippStatus:X4}). Check its supported print settings and IPP address.");

        logger.LogInformation("Printer accepted PDF job {JobId}; IPP status is 0x{IppStatus:X4}", job.Id, ippStatus);
        return null;
    }

    private static Uri ToHttpEndpoint(Uri printerUri)
    {
        var scheme = printerUri.Scheme.Equals("ipps", StringComparison.OrdinalIgnoreCase) ? "https" : "http";
        var port = printerUri.Port > 0 ? printerUri.Port : 631;
        return new UriBuilder(scheme, printerUri.Host, port, printerUri.AbsolutePath)
        {
            Query = printerUri.Query.TrimStart('?'),
        }.Uri;
    }

    private static byte[] BuildPrintJobHeader(Uri printerUri, PrintJob job)
    {
        using var stream = new MemoryStream();

        // IPP/1.1 header: version, Print-Job operation, request ID.
        WriteUInt16(stream, 1);
        WriteUInt16(stream, 1);
        WriteUInt16(stream, 0x0002);
        WriteUInt32(stream, 1);
        stream.WriteByte(0x01); // operation-attributes-tag

        WriteTextAttribute(stream, 0x47, "attributes-charset", "utf-8");
        WriteTextAttribute(stream, 0x48, "attributes-natural-language", "en");
        WriteTextAttribute(stream, 0x45, "printer-uri", printerUri.AbsoluteUri);
        WriteTextAttribute(stream, 0x42, "requesting-user-name", "Elevate Print Server");
        WriteTextAttribute(stream, 0x42, "job-name", SafeJobName(job.OriginalFilename));
        WriteTextAttribute(stream, 0x49, "document-format", "application/pdf");

        stream.WriteByte(0x02); // job-attributes-tag
        WriteIntegerAttribute(stream, "copies", Math.Clamp(job.Options.Copies, 1, 999));
        WriteKeywordAttribute(stream, "media", MediaKeyword(job.Options.PaperSize));
        WriteKeywordAttribute(stream, "sides", job.Options.Duplex.ToLowerInvariant() switch
        {
            "long-edge" => "two-sided-long-edge",
            "short-edge" => "two-sided-short-edge",
            _ => "one-sided",
        });
        WriteKeywordAttribute(stream, "print-color-mode", job.Options.Color.Equals("grayscale", StringComparison.OrdinalIgnoreCase) ? "monochrome" : "color");
        WriteEnumAttribute(stream, "orientation-requested", job.Options.Orientation.Equals("landscape", StringComparison.OrdinalIgnoreCase) ? 4 : 3);
        WriteKeywordAttribute(stream, "multiple-document-handling", job.Options.Collate
            ? "separate-documents-collated-copies"
            : "separate-documents-uncollated-copies");

        var ranges = ParsePageRanges(job.Options.PageRange);
        if (ranges.Count > 0)
            WriteRangeAttribute(stream, "page-ranges", ranges);

        if (!string.IsNullOrWhiteSpace(job.Options.InputTray) && !job.Options.InputTray.Equals("auto", StringComparison.OrdinalIgnoreCase))
            WriteKeywordAttribute(stream, "media-source", NormalizeKeyword(job.Options.InputTray));

        stream.WriteByte(0x03); // end-of-attributes-tag; the PDF begins immediately after this byte.
        return stream.ToArray();
    }

    private static string MediaKeyword(string paperSize) => paperSize.ToLowerInvariant() switch
    {
        "legal" => "na_legal_8.5x14in",
        "a4" => "iso_a4_210x297mm",
        _ => "na_letter_8.5x11in",
    };

    private static string SafeJobName(string value)
    {
        var safe = new string(value.Where(ch => !char.IsControl(ch)).Take(200).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(safe) ? "Print job" : safe;
    }

    private static string NormalizeKeyword(string value) => string.Join("-", value
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Select(part => new string(part.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-').ToArray()).ToLowerInvariant())
        .Where(part => part.Length > 0));

    private static List<(int Start, int End)> ParsePageRanges(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];

        var ranges = new List<(int Start, int End)>();
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length is < 1 or > 2 || !int.TryParse(ends[0], out var start) || start < 1)
                throw new InvalidOperationException($"The requested page range '{value}' is invalid.");

            var end = start;
            if (ends.Length == 2 && (!int.TryParse(ends[1], out end) || end < start))
                throw new InvalidOperationException($"The requested page range '{value}' is invalid.");

            ranges.Add((start, end));
        }

        return ranges;
    }

    private static void WriteTextAttribute(Stream stream, byte tag, string name, string value)
    {
        stream.WriteByte(tag);
        WriteBytesWithLength(stream, Encoding.UTF8.GetBytes(name));
        WriteBytesWithLength(stream, Encoding.UTF8.GetBytes(value));
    }

    private static void WriteKeywordAttribute(Stream stream, string name, string value) =>
        WriteTextAttribute(stream, 0x44, name, value);

    private static void WriteIntegerAttribute(Stream stream, string name, int value) =>
        WriteNumericAttribute(stream, 0x21, name, value);

    private static void WriteEnumAttribute(Stream stream, string name, int value) =>
        WriteNumericAttribute(stream, 0x23, name, value);

    private static void WriteNumericAttribute(Stream stream, byte tag, string name, int value)
    {
        stream.WriteByte(tag);
        WriteBytesWithLength(stream, Encoding.UTF8.GetBytes(name));
        WriteUInt16(stream, 4);
        WriteUInt32(stream, unchecked((uint)value));
    }

    private static void WriteRangeAttribute(Stream stream, string name, IReadOnlyList<(int Start, int End)> ranges)
    {
        for (var index = 0; index < ranges.Count; index++)
        {
            stream.WriteByte(0x33); // rangeOfInteger
            WriteBytesWithLength(stream, index == 0 ? Encoding.UTF8.GetBytes(name) : []);
            WriteUInt16(stream, 8);
            WriteUInt32(stream, unchecked((uint)ranges[index].Start));
            WriteUInt32(stream, unchecked((uint)ranges[index].End));
        }
    }

    private static void WriteBytesWithLength(Stream stream, byte[] bytes)
    {
        if (bytes.Length > ushort.MaxValue)
            throw new InvalidOperationException("An IPP print attribute is too long.");
        WriteUInt16(stream, (ushort)bytes.Length);
        stream.Write(bytes);
    }

    private static void WriteUInt16(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, checked((ushort)value));
        stream.Write(bytes);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }
}
