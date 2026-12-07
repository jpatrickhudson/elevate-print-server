using System.Text.Json;

namespace Elevate.PrintAgent;

public sealed record AgentConfiguration(
    string ApiUrl,
    string AgentToken,
    string PrinterUri,
    string PrinterName = "HP Color LaserJet Enterprise 5700")
{
    public static AgentConfiguration Load()
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ElevatePrintAgent",
            "agent.json");

        if (!File.Exists(path))
            throw new InvalidOperationException($"Agent configuration was not found at {path}. Run install-service.ps1 as Administrator.");

        var configuration = JsonSerializer.Deserialize<AgentConfiguration>(File.ReadAllText(path))
            ?? throw new InvalidOperationException("Agent configuration is empty or invalid.");

        if (!Uri.TryCreate(configuration.ApiUrl, UriKind.Absolute, out var apiUri) || apiUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("ApiUrl must be an HTTPS URL.");

        Require(configuration.AgentToken, nameof(AgentToken));
        if (!Uri.TryCreate(configuration.PrinterUri, UriKind.Absolute, out var printerUri) || (printerUri.Scheme != "ipp" && printerUri.Scheme != "ipps"))
            throw new InvalidOperationException("PrinterUri must be an ipp:// or ipps:// printer address.");
        Require(configuration.PrinterName, nameof(PrinterName));
        return configuration with { ApiUrl = configuration.ApiUrl.TrimEnd('/') };
    }

    private static void Require(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Agent configuration field {name} is required.");
    }
}
