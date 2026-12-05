using System.Diagnostics;
using System.Security.Principal;

namespace Elevate.PrintClient;

internal sealed class PrinterInstaller
{
    public string Install()
    {
        // The local print client listens only on loopback. Windows uses its inbox IPP class driver.
        var userSid = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("Could not identify the signed-in Windows user.");
        var script = "$ErrorActionPreference='Stop'; " +
            "$url='http://127.0.0.1:9631/ipp/'; $user='" + userSid + "'; $acl=netsh http show urlacl url=$url 2>&1; if ($LASTEXITCODE -ne 0) { netsh http add urlacl url=$url user=$user | Out-Null; if ($LASTEXITCODE -ne 0) { throw 'Could not register the local print queue.' } }; " +
            "Add-Printer -Name 'HP Color LaserJet Enterprise 5700' -IppURL 'http://127.0.0.1:9631/ipp/print' -ErrorAction SilentlyContinue; " +
            "if (-not (Get-Printer -Name 'HP Color LaserJet Enterprise 5700' -ErrorAction SilentlyContinue)) { " +
            "Add-Printer -Name 'HP Color LaserJet Enterprise 5700' -IppURL 'http://127.0.0.1:9631/ipp/print' }";
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-ExecutionPolicy"); start.ArgumentList.Add("Bypass"); start.ArgumentList.Add("-Command"); start.ArgumentList.Add(script);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Windows printer installer.");
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("Windows could not add the printer queue.");
        return "Printer added. Select HP Color LaserJet Enterprise 5700 from any app’s print dialog.";
    }
}
