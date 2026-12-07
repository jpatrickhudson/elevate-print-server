using System.Diagnostics;
using System.Security.Principal;

namespace Elevate.PrintClient;

internal sealed class PrinterInstaller
{
    public string Install()
    {
        // Windows must contact the loopback IPP listener during Add-Printer. MainForm
        // starts that listener before calling this method.
        var logDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ElevatePrintClient");
        Directory.CreateDirectory(logDirectory);
        var logPath = Path.Combine(logDirectory, "printer-install.log");
        var script = "$ErrorActionPreference='Stop'; " +
            "$name='HP Color LaserJet Enterprise 5700'; $uri='http://127.0.0.1:9631/ipp/print'; " +
            "$log=Join-Path (Join-Path $env:LOCALAPPDATA 'ElevatePrintClient') 'printer-install.log'; " +
            "try { " +
            "$old=Get-Printer -Name $name -ErrorAction SilentlyContinue; if ($old) { Remove-Printer -Name $name -ErrorAction Stop }; " +
            "Add-Printer -Name $name -IppURL $uri -ErrorAction Stop; " +
            "$printer=Get-Printer -Name $name -ErrorAction Stop; " +
            "if ($printer.DriverName -notmatch 'IPP Class Driver') { throw ('Unexpected printer driver: ' + $printer.DriverName) }; " +
            "Remove-Item -LiteralPath $log -Force -ErrorAction SilentlyContinue " +
            "} catch { $_ | Out-String | Set-Content -LiteralPath $log -Encoding UTF8; exit 1 }";
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-ExecutionPolicy"); start.ArgumentList.Add("Bypass"); start.ArgumentList.Add("-Command"); start.ArgumentList.Add(script);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Windows printer installer.");
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Windows did not finish adding the printer within 60 seconds. Restart Elevate Print Client and try once more.");
        }
        if (process.ExitCode != 0)
        {
            var details = File.Exists(logPath) ? File.ReadAllText(logPath).Trim() : "Windows could not add the printer queue.";
            throw new InvalidOperationException(details.Length == 0 ? "Windows could not add the printer queue." : details);
        }
        return "Printer added. Select HP Color LaserJet Enterprise 5700 from any app’s print dialog.";
    }
}
