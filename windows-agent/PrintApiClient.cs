using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Elevate.PrintAgent;

public sealed class PrintApiClient(HttpClient http, AgentConfiguration configuration)
{
    private readonly string _baseUrl = configuration.ApiUrl;
    private readonly string _token = configuration.AgentToken;

    public async Task<PrintJob?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, "/api/print/agent/jobs/next");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PrintJob>(cancellationToken: cancellationToken);
    }

    public async Task<string> DownloadAsync(string jobId, string destination, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, $"/api/print/agent/jobs/{Uri.EscapeDataString(jobId)}/file");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = File.Create(destination);
        await source.CopyToAsync(target, cancellationToken);
        return destination;
    }

    public async Task ReportAsync(string jobId, JobStatusUpdate update, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Post, $"/api/print/agent/jobs/{Uri.EscapeDataString(jobId)}/status");
        // The Worker treats a null errorMessage the same as an invalid value.
        // Omit it for successful jobs instead of serializing "errorMessage": null.
        request.Content = update.ErrorMessage is null
            ? JsonContent.Create(new { update.Status })
            : JsonContent.Create(update);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task HeartbeatAsync(CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Post, "/api/print/agent/heartbeat");
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, _baseUrl + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return request;
    }
}
