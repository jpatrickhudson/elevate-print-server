namespace Elevate.PrintAgent;

public sealed class PrintAgentWorker(
    ILogger<PrintAgentWorker> logger,
    PrintApiClient api,
    DocumentPrinter printer) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Elevate Print Agent started");
        var heartbeatTask = KeepHeartbeatAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var job = await api.ClaimNextAsync(stoppingToken);
                if (job is null)
                {
                    await Task.Delay(PollInterval, stoppingToken);
                    continue;
                }

                await ProcessAsync(job, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Print queue poll failed; retrying in {Seconds}s", PollInterval.TotalSeconds);
                await Task.Delay(PollInterval, stoppingToken);
            }
        }

        try { await heartbeatTask; } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task ProcessAsync(PrintJob job, CancellationToken cancellationToken)
    {
        var spoolDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ElevatePrintAgent", "spool");
        Directory.CreateDirectory(spoolDirectory);
        var safeName = string.Concat(job.OriginalFilename.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '-'));
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "print-job";
        var source = Path.Combine(spoolDirectory, $"{job.Id}-{safeName}");
        try
        {
            await api.DownloadAsync(job.Id, source, cancellationToken);
            var pages = await printer.PrintAsync(source, job, cancellationToken);
            logger.LogInformation("Job {JobId} was submitted to the printer queue ({Pages} pages)", job.Id, pages);
            await api.ReportAsync(job.Id, new JobStatusUpdate("submitted"), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            logger.LogError(error, "Print job {JobId} failed", job.Id);
            try
            {
                await api.ReportAsync(job.Id, new JobStatusUpdate("failed", error.Message), cancellationToken);
            }
            catch (Exception reportError)
            {
                logger.LogError(reportError, "Could not report failure for job {JobId}", job.Id);
            }
        }
        finally
        {
            try { File.Delete(source); } catch { /* best-effort cleanup */ }
            var convertedPdf = Path.ChangeExtension(source, ".pdf");
            if (!string.Equals(convertedPdf, source, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(convertedPdf); } catch { /* best-effort cleanup */ }
            }
        }
    }

    private async Task KeepHeartbeatAsync(CancellationToken cancellationToken)
    {
        await SendHeartbeatAsync(cancellationToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            await SendHeartbeatAsync(cancellationToken);
        }
    }

    private async Task SendHeartbeatAsync(CancellationToken cancellationToken)
    {
        try
        {
            await api.HeartbeatAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Could not refresh print agent heartbeat");
        }
    }
}
