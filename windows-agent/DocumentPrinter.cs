using System.Drawing;
using System.Drawing.Printing;
using System.Drawing.Drawing2D;
using PDFtoImage;
using SkiaSharp;

namespace Elevate.PrintAgent;

public sealed class DocumentPrinter(ILogger<DocumentPrinter> logger, AgentConfiguration configuration)
{
    private const int RenderDpi = 300;

    public Task<int?> PrintAsync(string source, PrintJob job, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Path.GetExtension(source).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The workstation must send print-ready PDF data.");

        using var pdf = File.OpenRead(source);
        var pageCount = Conversion.GetPageCount(pdf, leaveOpen: true);
        var pages = ParsePageRange(job.Options.PageRange, pageCount);
        pdf.Position = 0;

        using var document = new PrintDocument();
        document.DocumentName = job.OriginalFilename;
        document.PrinterSettings.PrinterName = configuration.PrinterName;
        if (!document.PrinterSettings.IsValid)
            throw new InvalidOperationException($"The Windows printer queue '{configuration.PrinterName}' is not installed or available to the print service. Install the HP printer on the NUC so it prints correctly there, then try again.");

        ConfigurePrinter(document, job);
        document.OriginAtMargins = false;
        var pagePosition = 0;
        document.PrintPage += (_, args) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pagePosition >= pages.Count)
            {
                args.HasMorePages = false;
                return;
            }

            var pageIndex = pages[pagePosition++];
            pdf.Position = 0;
            using var bitmap = Conversion.ToImage(pdf, leaveOpen: true, page: pageIndex,
                options: new RenderOptions(Dpi: RenderDpi, WithAnnotations: true, WithFormFill: true));
            using var image = ToBitmap(bitmap);

            args.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            args.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            args.Graphics.SmoothingMode = SmoothingMode.HighQuality;

            // Use the printer driver's real clip rectangle. MarginBounds is in page coordinates,
            // while the graphics origin may be offset to the printable area on WSD/IPP queues.
            // Mixing those coordinate systems can shift the image into the clipped region.
            var bounds = args.Graphics.VisibleClipBounds;
            var factor = Math.Min(bounds.Width / image.Width, bounds.Height / image.Height);
            var width = Math.Max(1f, image.Width * factor);
            var height = Math.Max(1f, image.Height * factor);
            var destination = new RectangleF(
                bounds.Left + (bounds.Width - width) / 2,
                bounds.Top + (bounds.Height - height) / 2,
                width,
                height);
            args.Graphics.DrawImage(image, destination);
            args.HasMorePages = pagePosition < pages.Count;

            logger.LogInformation("Rendered PDF page {Page} of {PageCount} at {Dpi} DPI. Driver clip bounds are {ClipBounds}; page bounds are {PageBounds}; margin bounds are {MarginBounds}", pageIndex + 1, pageCount, RenderDpi, bounds, args.PageBounds, args.MarginBounds);
        };

        logger.LogInformation("Submitting {Filename} through Windows printer queue {Printer}; paper {Paper}, orientation {Orientation}, copies {Copies}, color {Color}, duplex {Duplex}",
            job.OriginalFilename, configuration.PrinterName, job.Options.PaperSize, job.Options.Orientation,
            job.Options.Copies, job.Options.Color, job.Options.Duplex);
        document.Print();
        return Task.FromResult<int?>(pages.Count);
    }

    private static Bitmap ToBitmap(SKBitmap bitmap)
    {
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("The PDF page could not be prepared for Windows printing.");
        using var stream = new MemoryStream();
        encoded.SaveTo(stream);
        stream.Position = 0;
        using var decoded = new Bitmap(stream);
        return new Bitmap(decoded);
    }

    private static void ConfigurePrinter(PrintDocument document, PrintJob job)
    {
        var settings = document.PrinterSettings;
        settings.Copies = (short)Math.Clamp(job.Options.Copies, 1, short.MaxValue);
        settings.Collate = job.Options.Collate;
        settings.Duplex = job.Options.Duplex.ToLowerInvariant() switch
        {
            "long-edge" => Duplex.Vertical,
            "short-edge" => Duplex.Horizontal,
            _ => Duplex.Simplex,
        };

        document.DefaultPageSettings.Color = !job.Options.Color.Equals("grayscale", StringComparison.OrdinalIgnoreCase);
        document.DefaultPageSettings.Landscape = job.Options.Orientation.Equals("landscape", StringComparison.OrdinalIgnoreCase);
        document.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);

        var expectedKind = job.Options.PaperSize.ToLowerInvariant() switch
        {
            "legal" => PaperKind.Legal,
            "a4" => PaperKind.A4,
            _ => PaperKind.Letter,
        };
        var paper = settings.PaperSizes.Cast<PaperSize>().FirstOrDefault(size => size.Kind == expectedKind);
        if (paper is null)
            throw new InvalidOperationException($"The Windows printer queue '{settings.PrinterName}' does not offer {job.Options.PaperSize} paper.");
        document.DefaultPageSettings.PaperSize = paper;

        if (!string.IsNullOrWhiteSpace(job.Options.InputTray) && !job.Options.InputTray.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var source = settings.PaperSources.Cast<PaperSource>().FirstOrDefault(item =>
                item.SourceName.Contains(job.Options.InputTray, StringComparison.OrdinalIgnoreCase));
            if (source is not null) document.DefaultPageSettings.PaperSource = source;
        }
    }

    private static List<int> ParsePageRange(string? value, int pageCount)
    {
        if (string.IsNullOrWhiteSpace(value)) return Enumerable.Range(0, pageCount).ToList();

        var result = new SortedSet<int>();
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (!int.TryParse(ends[0], out var start) || start < 1 || start > pageCount ||
                (ends.Length > 2) || (ends.Length == 2 && (!int.TryParse(ends[1], out var end) || end < start || end > pageCount)))
                throw new InvalidOperationException($"The requested page range '{value}' is invalid for a {pageCount}-page document.");
            var last = ends.Length == 1 ? start : int.Parse(ends[1]);
            for (var page = start; page <= last; page++) result.Add(page - 1);
        }
        if (result.Count == 0) throw new InvalidOperationException("Select at least one page to print.");
        return result.ToList();
    }
}
