namespace Elevate.PrintAgent;

public sealed record PrintJob(
    string Id,
    string OriginalFilename,
    string MimeType,
    string UserId,
    PrintOptions Options);

public sealed record PrintOptions(
    int Copies,
    string Color,
    string Duplex,
    string PaperSize,
    string InputTray,
    string Orientation,
    string PageRange,
    bool Collate);

public sealed record JobStatusUpdate(string Status, string? ErrorMessage = null);
