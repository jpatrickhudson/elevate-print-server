using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Elevate.PrintAgent;

internal static class PdfPageScaler
{
    // Reserve half an inch so printer hardware with larger unprintable regions
    // cannot clip the page edge. The printer is also asked to fit the PDF.
    private const double PrintableMarginPoints = 36;

    public static PdfFitResult CreatePrintableCopy(string sourcePath, string destinationPath, string paperSize, string orientation)
    {
        var (pageWidth, pageHeight) = MediaSize(paperSize);
        if (orientation.Equals("landscape", StringComparison.OrdinalIgnoreCase))
            (pageWidth, pageHeight) = (Math.Max(pageWidth, pageHeight), Math.Min(pageWidth, pageHeight));
        else
            (pageWidth, pageHeight) = (Math.Min(pageWidth, pageHeight), Math.Max(pageWidth, pageHeight));

        using var form = XPdfForm.FromFile(sourcePath);
        using var output = new PdfDocument();
        var smallestScale = 1d;

        for (var pageNumber = 1; pageNumber <= form.PageCount; pageNumber++)
        {
            form.PageNumber = pageNumber;
            var sourceWidth = form.PointWidth;
            var sourceHeight = form.PointHeight;
            if (sourceWidth <= 0 || sourceHeight <= 0)
                throw new InvalidOperationException($"PDF page {pageNumber} has invalid dimensions.");

            var availableWidth = pageWidth - PrintableMarginPoints * 2;
            var availableHeight = pageHeight - PrintableMarginPoints * 2;
            var scale = Math.Min(1d, Math.Min(availableWidth / sourceWidth, availableHeight / sourceHeight));
            smallestScale = Math.Min(smallestScale, scale);
            var drawWidth = sourceWidth * scale;
            var drawHeight = sourceHeight * scale;
            var target = output.AddPage();
            target.Width = XUnit.FromPoint(pageWidth);
            target.Height = XUnit.FromPoint(pageHeight);

            using var graphics = XGraphics.FromPdfPage(target);
            graphics.DrawImage(form,
                (pageWidth - drawWidth) / 2,
                (pageHeight - drawHeight) / 2,
                drawWidth,
                drawHeight);
        }

        output.Save(destinationPath);
        return new PdfFitResult(form.PageCount, smallestScale, PrintableMarginPoints / 72d);
    }

    private static (double Width, double Height) MediaSize(string value) => value.ToLowerInvariant() switch
    {
        "legal" => (612, 1008),
        "a4" => (595.28, 841.89),
        _ => (612, 792),
    };
}

internal sealed record PdfFitResult(int Pages, double SmallestScale, double MarginInches);
