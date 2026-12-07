using System.Buffers.Binary;
using System.Text;

namespace Elevate.PrintClient;

internal sealed class IppRequest
{
    public const ushort PrintJob = 0x0002;
    public const ushort ValidateJob = 0x0004;
    public const ushort GetPrinterAttributes = 0x000B;
    public byte VersionMajor { get; private init; }
    public byte VersionMinor { get; private init; }
    public ushort Operation { get; private init; }
    public int RequestId { get; private init; }
    public int DocumentOffset { get; private set; }
    public byte[] Raw { get; private init; } = [];
    public byte[] Document => DocumentOffset <= Raw.Length ? Raw[DocumentOffset..] : [];
    private Dictionary<string, byte[]> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? GetText(string name) => Attributes.TryGetValue(name, out var value) ? Encoding.UTF8.GetString(value) : null;
    public int? GetInt(string name) => Attributes.TryGetValue(name, out var value) && value.Length >= 4 ? BinaryPrimitives.ReadInt32BigEndian(value) : null;
    public bool GetBool(string name) => Attributes.TryGetValue(name, out var value) && value.Length > 0 && value[0] != 0;

    public static IppRequest Parse(byte[] bytes)
    {
        if (bytes.Length < 9) throw new InvalidDataException("Invalid IPP request.");
        var result = new IppRequest { Raw = bytes, VersionMajor = bytes[0], VersionMinor = bytes[1], Operation = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2, 2)), RequestId = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(4, 4)) };
        var index = 8;
        string lastName = "";
        while (index < bytes.Length)
        {
            var tag = bytes[index++];
            if (tag == 0x03) { result.DocumentOffset = index; return result; }
            if (tag is >= 0x01 and <= 0x0F) continue;
            if (index + 2 > bytes.Length) break;
            var nameLength = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(index, 2)); index += 2;
            if (nameLength > 0)
            {
                if (index + nameLength > bytes.Length) break;
                lastName = Encoding.UTF8.GetString(bytes, index, nameLength); index += nameLength;
            }
            if (index + 2 > bytes.Length) break;
            var valueLength = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(index, 2)); index += 2;
            if (index + valueLength > bytes.Length) break;
            if (lastName.Length > 0) result.Attributes[lastName] = bytes.AsSpan(index, valueLength).ToArray();
            index += valueLength;
        }
        throw new InvalidDataException("IPP request has no end-of-attributes marker.");
    }
}

internal sealed class IppResponse
{
    private readonly int _requestId;
    private readonly ushort _status;
    private readonly byte _versionMajor;
    private readonly byte _versionMinor;
    private readonly List<(byte Group, byte Tag, string Name, byte[] Value)> _attributes = [];

    private IppResponse(int requestId, ushort status, IppRequest request)
    {
        _requestId = requestId;
        _status = status;
        (_versionMajor, _versionMinor) = ResponseVersion(request);
    }
    public static IppResponse Success(IppRequest request, int jobId = 0)
    {
        var result = new IppResponse(request.RequestId, 0x0000, request);
        if (jobId > 0) result.Add(0x02, 0x21, "job-id", jobId).Add(0x02, 0x23, "job-state", 3);
        return result;
    }
    public static IppResponse Error(IppRequest request, ushort status, string message) => new IppResponse(request.RequestId, status, request).Add(0x01, 0x41, "status-message", message);

    public static IppResponse PrinterAttributes(IppRequest request)
    {
        var result = new IppResponse(request.RequestId, 0x0000, request);
        result.Add(0x01, 0x47, "attributes-charset", "utf-8").Add(0x01, 0x48, "attributes-natural-language", "en");
        result.Add(0x04, 0x45, "printer-uri-supported", "http://127.0.0.1:9631/ipp/print")
            .Add(0x04, 0x45, "printer-uuid", "urn:uuid:82a4302e-c78f-4a18-9c74-a7f86c6d5700")
            .Add(0x04, 0x42, "printer-name", "HP Color LaserJet Enterprise 5700")
            .Add(0x04, 0x41, "printer-info", "HP Color LaserJet Enterprise 5700 via Elevate")
            .Add(0x04, 0x41, "printer-make-and-model", "Elevate Print Server")
            .Add(0x04, 0x23, "printer-state", 3)
            .Add(0x04, 0x22, "printer-is-accepting-jobs", true)
            .Add(0x04, 0x44, "printer-state-reasons", "none")
            .Add(0x04, 0x21, "operations-supported", 0x0002)
            .Add(0x04, 0x21, "operations-supported", 0x0004)
            .Add(0x04, 0x21, "operations-supported", 0x000B)
            .Add(0x04, 0x44, "ipp-versions-supported", "1.1")
            .Add(0x04, 0x44, "ipp-versions-supported", "2.0")
            .Add(0x04, 0x47, "charset-configured", "utf-8")
            .Add(0x04, 0x47, "charset-supported", "utf-8")
            .Add(0x04, 0x48, "natural-language-configured", "en")
            .Add(0x04, 0x48, "generated-natural-language-supported", "en")
            .Add(0x04, 0x44, "uri-authentication-supported", "none")
            .Add(0x04, 0x44, "uri-security-supported", "none")
            .Add(0x04, 0x49, "document-format-supported", "application/pdf")
            .Add(0x04, 0x49, "document-format-default", "application/pdf")
            .Add(0x04, 0x44, "sides-supported", "one-sided")
            .Add(0x04, 0x44, "sides-supported", "two-sided-long-edge")
            .Add(0x04, 0x44, "sides-supported", "two-sided-short-edge")
            .Add(0x04, 0x22, "color-supported", true)
            .Add(0x04, 0x44, "media-supported", "na-letter")
            .Add(0x04, 0x44, "media-supported", "na-legal")
            .Add(0x04, 0x44, "media-supported", "iso-a4");
        return result;
    }

    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        stream.Write([_versionMajor, _versionMinor]);
        WriteUInt16(stream, _status);
        WriteInt32(stream, _requestId);
        byte currentGroup = 0;
        string? previousName = null;
        foreach (var attribute in _attributes)
        {
            if (attribute.Group != currentGroup) { stream.WriteByte(attribute.Group); currentGroup = attribute.Group; previousName = null; }
            stream.WriteByte(attribute.Tag);
            var name = attribute.Name == previousName ? [] : Encoding.UTF8.GetBytes(attribute.Name);
            WriteUInt16(stream, (ushort)name.Length); stream.Write(name);
            WriteUInt16(stream, (ushort)attribute.Value.Length); stream.Write(attribute.Value);
            previousName = attribute.Name;
        }
        stream.WriteByte(0x03);
        return stream.ToArray();
    }

    private IppResponse Add(byte group, byte tag, string name, string value) { _attributes.Add((group, tag, name, Encoding.UTF8.GetBytes(value))); return this; }
    private IppResponse Add(byte group, byte tag, string name, bool value) { _attributes.Add((group, tag, name, [value ? (byte)1 : (byte)0])); return this; }
    private IppResponse Add(byte group, byte tag, string name, int value) { var bytes = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); _attributes.Add((group, tag, name, bytes)); return this; }
    private static (byte Major, byte Minor) ResponseVersion(IppRequest request) => request.VersionMajor switch
    {
        1 when request.VersionMinor <= 1 => (request.VersionMajor, request.VersionMinor),
        2 when request.VersionMinor == 0 => (request.VersionMajor, request.VersionMinor),
        _ => (2, 0)
    };
    private static void WriteUInt16(Stream stream, ushort value) { Span<byte> bytes = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(bytes, value); stream.Write(bytes); }
    private static void WriteInt32(Stream stream, int value) { Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); stream.Write(bytes); }
}
