using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Elevate.PrintClient;

public sealed class PrintGatewayHost : IDisposable
{
    private static int _nextJobId;
    private readonly HttpListener _listener = new();
    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromMinutes(2) };
    private CancellationTokenSource? _stop;
    private string _apiUrl = "";
    private string _token = "";
    private Action<string>? _status;

    public void Start(string apiUrl, string token, Action<string> status)
    {
        if (_listener.IsListening) return;
        _apiUrl = apiUrl; _token = token; _status = status;
        _listener.Prefixes.Add("http://127.0.0.1:9631/ipp/");
        _listener.Start();
        _stop = new CancellationTokenSource();
        _ = ListenAsync(_stop.Token);
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync().WaitAsync(cancellationToken); }
            catch (OperationCanceledException) { break; }
            catch (HttpListenerException) { break; }
            _ = Task.Run(() => HandleAsync(context, cancellationToken), cancellationToken);
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        try
        {
            context.Response.Headers["Cache-Control"] = "no-store";
            if (context.Request.HttpMethod != "POST" || context.Request.Url?.AbsolutePath != "/ipp/print")
            {
                context.Response.StatusCode = 404; return;
            }
            if (context.Request.ContentType?.StartsWith("application/ipp", StringComparison.OrdinalIgnoreCase) != true)
            {
                context.Response.StatusCode = 415; return;
            }
            if (context.Request.ContentLength64 > 31 * 1024 * 1024)
            {
                context.Response.StatusCode = 413; return;
            }
            using var buffer = new MemoryStream();
            await context.Request.InputStream.CopyToAsync(buffer, cancellationToken);
            var request = IppRequest.Parse(buffer.ToArray());
            IppResponse reply;
            if (request.Operation == IppRequest.GetPrinterAttributes)
            {
                reply = IppResponse.PrinterAttributes(request.RequestId);
            }
            else if (request.Operation is IppRequest.PrintJob or IppRequest.ValidateJob)
            {
                var format = request.GetText("document-format") ?? "application/octet-stream";
                if (!AllowedFormats.Contains(format)) reply = IppResponse.Error(request, 0x040B, "This print format is not supported by the client.");
                else if (request.Operation == IppRequest.ValidateJob) reply = IppResponse.Success(request);
                else
                {
                    try
                    {
                        await UploadJobAsync(request, format, cancellationToken);
                        _status?.Invoke($"A print job from {request.GetText("requesting-user-name") ?? "this computer"} was sent to the office queue.");
                        reply = IppResponse.Success(request, Interlocked.Increment(ref _nextJobId));
                    }
                    catch (Exception error) { reply = IppResponse.Error(request, 0x0500, error.Message); }
                }
            }
            else reply = IppResponse.Error(request, 0x0501, "This printer operation is not supported.");

            var bytes = reply.ToBytes();
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/ipp";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes, cancellationToken);
        }
        catch
        {
            try { context.Response.StatusCode = 400; } catch { }
        }
        finally { try { context.Response.Close(); } catch { } }
    }

    private async Task UploadJobAsync(IppRequest request, string format, CancellationToken cancellationToken)
    {
        if (request.Document.Length == 0) throw new InvalidOperationException("The print job did not include document data.");
        var extension = format.ToLowerInvariant() switch
        {
            "application/pdf" => ".pdf",
            "application/postscript" => ".ps",
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            _ => throw new InvalidOperationException($"The operating system sent an unsupported format: {format}.")
        };
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(request.Document);
        file.Headers.ContentType = new MediaTypeHeaderValue(format);
        content.Add(file, "file", SafeTitle(request.GetText("document-name") ?? "print-job") + extension);
        var options = new
        {
            copies = Math.Clamp(request.GetInt("copies") ?? 1, 1, 50),
            color = request.GetText("print-color-mode") == "monochrome" ? "grayscale" : "color",
            duplex = request.GetText("sides") switch { "two-sided-long-edge" => "long-edge", "two-sided-short-edge" => "short-edge", _ => "simplex" },
            paperSize = NormalizeMedia(request.GetText("media") ?? "na-letter"),
            inputTray = "auto",
            orientation = request.GetInt("orientation-requested") == 4 ? "landscape" : "portrait",
            pageRange = "",
            collate = request.GetText("multiple-document-handling")?.Contains("collated", StringComparison.OrdinalIgnoreCase) ?? false
        };
        content.Add(new StringContent(JsonSerializer.Serialize(options), Encoding.UTF8, "application/json"), "options");
        using var message = new HttpRequestMessage(HttpMethod.Post, _apiUrl + "/api/print/jobs") { Content = content };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        using var response = await _client.SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            try { throw new InvalidOperationException(JsonDocument.Parse(text).RootElement.GetProperty("error").GetString() ?? "The print server rejected the job."); }
            catch (KeyNotFoundException) { throw new InvalidOperationException($"The print server rejected the job (HTTP {(int)response.StatusCode})."); }
        }
    }

    private static string NormalizeMedia(string media) => media switch { "na-letter" => "letter", "na-legal" => "legal", "iso-a4" => "a4", _ => media };
    private static string SafeTitle(string value) => new(value.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.').Take(120).ToArray());
    private static readonly HashSet<string> AllowedFormats = new(StringComparer.OrdinalIgnoreCase) { "application/pdf", "application/postscript", "image/jpeg", "image/png" };

    public void Dispose() { _stop?.Cancel(); if (_listener.IsListening) _listener.Stop(); _listener.Close(); _client.Dispose(); _stop?.Dispose(); }
}
