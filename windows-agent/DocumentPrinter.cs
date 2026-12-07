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

        logger.LogInformation(
            "Sending original PDF {Filename} ({Bytes} bytes) to printer at {PrinterUri} using native IPP",
            job.OriginalFilename, pdf.Length, configuration.PrinterUri);

        var result = await SendPrintJobAsync(endpoint, printerUri, job, pdf, 2, 0, true, 1, cancellationToken);
        EnsureHttpSuccess(result);
        var ippStatus = ReadIppStatus(result.Body);
        var firstFailure = ippStatus >= 0x0100 ? DescribeIppFailure(result.Body, ippStatus) : null;

        // If the printer rejects the full settings request as malformed, retry once using
        // only required operation attributes and the printer's defaults.
        // A 0x0400 response means the first request was rejected, so it was not queued.
        if (ippStatus == 0x0400)
        {
            logger.LogWarning(
                "Printer rejected the full IPP 2.0 settings request for job {JobId}; retrying native PDF with printer defaults",
                job.Id);
            result = await SendPrintJobAsync(endpoint, printerUri, job, pdf, 2, 0, false, 2, cancellationToken);
            EnsureHttpSuccess(result);
            ippStatus = ReadIppStatus(result.Body);
            if (ippStatus < 0x0100)
                logger.LogWarning("Printer accepted job {JobId} with its default print settings after rejecting requested settings", job.Id);
        }

        if (ippStatus >= 0x0100)
        {
            var detail = DescribeIppFailure(result.Body, ippStatus);
            if (firstFailure is not null)
                detail = $"{firstFailure} The retry using the printer's default settings also failed: {detail}";
            throw new InvalidOperationException(detail);
        }

        logger.LogInformation("Printer accepted PDF job {JobId}; IPP status is 0x{IppStatus:X4}", job.Id, ippStatus);
        return null;
    }

    private async Task<PrintResponse> SendPrintJobAsync(
        Uri endpoint,
        Uri printerUri,
        PrintJob job,
        byte[] pdf,
        int versionMajor,
        int versionMinor,
        bool includePrintOptions,
        uint requestId,
        CancellationToken cancellationToken)
    {
        var ippHeader = BuildPrintJobHeader(printerUri, job, versionMajor, versionMinor, includePrintOptions, requestId);
        var requestBody = new byte[checked(ippHeader.Length + pdf.Length)];
        Buffer.BlockCopy(ippHeader, 0, requestBody, 0, ippHeader.Length);
        Buffer.BlockCopy(pdf, 0, requestBody, ippHeader.Length, pdf.Length);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(requestBody),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/ipp");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        return new PrintResponse(
            (int)response.StatusCode,
            response.ReasonPhrase ?? "",
            await response.Content.ReadAsByteArrayAsync(cancellationToken));
    }

    private static void EnsureHttpSuccess(PrintResponse response)
    {
        if (response.HttpStatusCode is < 200 or >= 300)
        {
            var detail = Encoding.UTF8.GetString(response.Body).Trim();
            if (detail.Length > 300) detail = detail[..300];
            throw new InvalidOperationException(
                $"The printer returned HTTP {response.HttpStatusCode} ({response.ReasonPhrase}) for IPP. {detail}".Trim());
        }
    }

    private static ushort ReadIppStatus(byte[] responseBody)
    {
        if (responseBody.Length < 8)
            throw new InvalidOperationException("The printer returned an incomplete IPP response.");
        return BinaryPrimitives.ReadUInt16BigEndian(responseBody.AsSpan(2, 2));
    }

    private static string DescribeIppFailure(byte[] responseBody, ushort status)
    {
        var description = status switch
        {
            0x0400 => "client-error-bad-request (the printer could not parse the IPP request syntax)",
            0x0401 => "client-error-forbidden",
            0x0402 => "client-error-not-authenticated",
            0x0404 => "client-error-not-found",
            0x0405 => "client-error-not-possible",
            0x040B => "client-error-attributes-or-values-not-supported",
            0x0503 => "server-error-version-not-supported",
            _ => "printer error",
        };
        var details = ReadIppErrorDetails(responseBody);
        return $"The printer rejected the IPP print request: {description} (0x{status:X4}).{details}";
    }

    private static string ReadIppErrorDetails(byte[] responseBody)
    {
        var cursor = 8;
        byte group = 0;
        string? previousName = null;
        string? statusMessage = null;
        var unsupported = new List<string>();

        while (cursor < responseBody.Length)
        {
            var tag = responseBody[cursor++];
            if (tag == 0x03) break;
            if (tag <= 0x0f)
            {
                group = tag;
                previousName = null;
                continue;
            }

            if (!TryReadIppField(responseBody, ref cursor, out var name, out var value)) break;
            if (name.Length > 0) previousName = name;
            if (previousName is null) continue;

            var valueText = DecodeIppValue(tag, value);
            if (group == 0x01 && previousName == "status-message" && !string.IsNullOrWhiteSpace(valueText))
                statusMessage = valueText;
            if (group == 0x05)
                unsupported.Add(valueText.Length == 0 ? previousName : $"{previousName}={valueText}");
        }

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(statusMessage)) parts.Add($"Printer message: {statusMessage}");
        if (unsupported.Count > 0) parts.Add($"Unsupported attributes: {string.Join(", ", unsupported.Distinct().Take(12))}");
        return parts.Count == 0 ? "" : " " + string.Join(". ", parts) + ".";
    }

    private static bool TryReadIppField(byte[] data, ref int cursor, out string name, out byte[] value)
    {
        name = "";
        value = [];
        if (cursor + 2 > data.Length) return false;
        var nameLength = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(cursor, 2));
        cursor += 2;
        if (cursor + nameLength + 2 > data.Length) return false;
        name = Encoding.UTF8.GetString(data, cursor, nameLength);
        cursor += nameLength;
        var valueLength = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(cursor, 2));
        cursor += 2;
        if (cursor + valueLength > data.Length) return false;
        value = data.AsSpan(cursor, valueLength).ToArray();
        cursor += valueLength;
        return true;
    }

    private static string DecodeIppValue(byte tag, byte[] value)
    {
        if ((tag == 0x21 || tag == 0x23) && value.Length == 4)
            return BinaryPrimitives.ReadInt32BigEndian(value).ToString();
        if (tag == 0x22 && value.Length == 1)
            return value[0] == 0 ? "false" : "true";
        if ((tag == 0x33 || tag == 0x34) && value.Length == 8)
            return $"{BinaryPrimitives.ReadInt32BigEndian(value)}-{BinaryPrimitives.ReadInt32BigEndian(value.AsSpan(4))}";
        return Encoding.UTF8.GetString(value).Trim('\0', ' ', '\r', '\n');
    }

    private sealed record PrintResponse(int HttpStatusCode, string ReasonPhrase, byte[] Body);

    private static Uri ToHttpEndpoint(Uri printerUri)
    {
        var scheme = printerUri.Scheme.Equals("ipps", StringComparison.OrdinalIgnoreCase) ? "https" : "http";
        var port = printerUri.Port > 0 ? printerUri.Port : 631;
        return new UriBuilder(scheme, printerUri.Host, port, printerUri.AbsolutePath)
        {
            Query = printerUri.Query.TrimStart('?'),
        }.Uri;
    }

    private static byte[] BuildPrintJobHeader(Uri printerUri, PrintJob job, int versionMajor, int versionMinor, bool includePrintOptions, uint requestId)
    {
        using var stream = new MemoryStream();

        // IPP's version-number is two single-byte fields (major, then minor),
        // not two 16-bit integers. Writing each as a short shifts every field
        // that follows and causes printers to reject Print-Job as malformed.
        stream.WriteByte(checked((byte)versionMajor));
        stream.WriteByte(checked((byte)versionMinor));
        WriteUInt16(stream, 0x0002);
        WriteUInt32(stream, requestId);
        stream.WriteByte(0x01); // operation-attributes-tag

        WriteTextAttribute(stream, 0x47, "attributes-charset", "utf-8");
        WriteTextAttribute(stream, 0x48, "attributes-natural-language", "en");
        WriteTextAttribute(stream, 0x45, "printer-uri", printerUri.AbsoluteUri);
        WriteTextAttribute(stream, 0x42, "requesting-user-name", "Elevate Print Server");
        WriteTextAttribute(stream, 0x42, "job-name", SafeJobName(job.OriginalFilename));
        WriteTextAttribute(stream, 0x49, "document-format", "application/pdf");

        stream.WriteByte(0x02); // job-attributes-tag
        // Fit the entire PDF page inside the printer's printable area. This HP
        // supports the standardized "fit" mode; without it, full-bleed artwork
        // is clipped when the original-size PDF reaches the printer.
        WriteKeywordAttribute(stream, "print-scaling", "fit");

        if (includePrintOptions)
        {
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
        }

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
