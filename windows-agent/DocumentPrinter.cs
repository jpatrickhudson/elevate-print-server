using System.Diagnostics;

namespace Elevate.PrintAgent;

public sealed class DocumentPrinter(ILogger<DocumentPrinter> logger, AgentConfiguration configuration)
{
    private readonly string _printerName = configuration.PrinterQueueName;
    private readonly string _sumatraPath = configuration.SumatraPath;
    private readonly string _libreOfficePath = configuration.LibreOfficePath;
    private readonly string _ghostscriptPath = configuration.GhostscriptPath;

    public async Task<int?> PrintAsync(string source, PrintJob job, CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (extension is not (".pdf" or ".ps" or ".docx" or ".xlsx" or ".pptx" or ".jpg" or ".jpeg" or ".png"))
            throw new InvalidOperationException("The submitted file type is not supported.");

        var pdf = extension switch
        {
            ".pdf" => source,
            ".ps" => await ConvertPostScriptToPdfAsync(source, cancellationToken),
            _ => await ConvertToPdfAsync(source, cancellationToken),
        };
        var settings = BuildSettings(job.Options);
        logger.LogInformation("Submitting {Filename} to {Printer} with settings {Settings}", job.OriginalFilename, _printerName, settings);
        await RunAsync(_sumatraPath,
            ["-silent", "-print-to", _printerName, "-print-settings", settings, pdf],
            cancellationToken);

        if (pdf != source)
        {
            try { File.Delete(pdf); } catch { /* best-effort cleanup */ }
        }
        return null;
    }

    private async Task<string> ConvertPostScriptToPdfAsync(string source, CancellationToken cancellationToken)
    {
        var output = Path.ChangeExtension(source, ".pdf");
        try { File.Delete(output); } catch { }
        await RunAsync(_ghostscriptPath,
            ["-dSAFER", "-dBATCH", "-dNOPAUSE", "-sDEVICE=pdfwrite", $"-sOutputFile={output}", source],
            cancellationToken);
        if (!File.Exists(output))
            throw new InvalidOperationException("PostScript conversion did not produce a PDF. Check the Ghostscript installation.");
        return output;
    }

    private async Task<string> ConvertToPdfAsync(string source, CancellationToken cancellationToken)
    {
        var outputDirectory = Path.GetDirectoryName(source)!;
        var expected = Path.ChangeExtension(source, ".pdf");
        try { File.Delete(expected); } catch { }

        await RunAsync(_libreOfficePath,
            ["--headless", "--convert-to", "pdf", "--outdir", outputDirectory, source],
            cancellationToken);

        if (!File.Exists(expected))
            throw new InvalidOperationException("Document conversion did not produce a PDF. Check the LibreOffice installation and file format.");
        return expected;
    }

    private static string BuildSettings(PrintOptions options)
    {
        var settings = new List<string>();
        if (options.PageRange.Length > 0) settings.Add(options.PageRange);
        settings.Add(options.Color == "grayscale" ? "monochrome" : "color");
        settings.Add(options.Duplex switch
        {
            "long-edge" => "duplexlong",
            "short-edge" => "duplexshort",
            _ => "simplex",
        });
        settings.Add($"{Math.Clamp(options.Copies, 1, 50)}x");
        settings.Add(options.Collate ? "collate" : "nocollate");
        settings.Add("fit");
        settings.Add($"paper={NormalizePaper(options.PaperSize)}");
        settings.Add($"bin={NormalizeTray(options.InputTray)}");
        if (options.Orientation == "landscape") settings.Add("rotate=90");
        return string.Join(',', settings);
    }

    private static string NormalizePaper(string value) => value switch
    {
        "letter" => "letter",
        "legal" => "legal",
        "executive" => "executive",
        "statement" => "statement",
        "oficio" => "oficio",
        "4x6" => "4 x 6",
        "5x7" => "5 x 7",
        "5x8" => "5 x 8",
        _ => "letter",
    };

    private static string NormalizeTray(string value) => value switch
    {
        "tray1" => "1",
        "tray2" => "2",
        _ => "auto",
    };

    private static async Task RunAsync(string executable, IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {Path.GetFileName(executable)}.");
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(executable)} exited with code {process.ExitCode}.");
    }
}
