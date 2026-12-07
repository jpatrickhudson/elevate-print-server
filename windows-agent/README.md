# Elevate Print Agent

The Windows 11 Pro NUC runs this single service. It polls Elevate over outbound HTTPS, renders each PDF page inside the agent, and sends it to the NUC's installed Windows printer queue. The HP driver handles the printer-specific page area and device options. The agent package bundles its PDF renderer; no separate converter program is installed.

## NUC prerequisites

- Install the HP Color LaserJet Enterprise 5700 on the NUC and confirm that a direct test print from the NUC is correct.
- Use the printer queue name shown in Windows **Settings > Bluetooth & devices > Printers & scanners**. The default expected name is `HP Color LaserJet Enterprise 5700`.
- On a Windows build machine, install the .NET 10 SDK. The GitHub Actions build publishes the self-contained service package.

## Configure and install

Run PowerShell as Administrator:

```powershell
.\install-service.ps1 `
  -PublishDirectory .\publish `
  -ApiUrl https://elevate-print-server-test.elevatesocial.workers.dev `
  -PrinterUri 'ipp://192.168.50.2/ipp/print'
```

`PrinterUri` remains in the installer command for compatibility with earlier packages; printing now goes through the Windows queue. If Windows uses a different queue name, add `-PrinterName 'name shown in Settings'`. When updating an existing install, the installer reuses its saved Worker token, so it does not need to be pasted again. The configuration stays in `%ProgramData%\ElevatePrintAgent\agent.json`, readable only by Local System and local Administrators. The service starts automatically with restart recovery after failures.

## Supported settings

The agent renders PDF pages at 300 DPI and fits the full page, without stretching, inside the printer driver's reported printable area. It passes paper size, orientation, copies, color, duplex, and page range to the installed Windows printer queue. Event Viewer > Windows Logs > Application records queue submission and the page and printable-area dimensions. A successful queue submission means Windows accepted the job; confirm the paper physically printed at the device.

The agent deletes its local temporary file after each attempt. Cloud print files remain available for reprints for up to 30 days, after which scheduled cleanup removes them.
