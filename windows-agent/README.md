# Elevate Print Agent

The Windows 11 Pro NUC runs this single service. It polls Elevate over outbound HTTPS and sends each original PDF directly to the printer's IPP endpoint. The printer handles PDF rendering natively; the agent does not need a Windows printer queue, third-party converter, or separate print dependency.

## NUC prerequisites

- Enable the printer's IPP service and reserve its office-network address. The HP Color LaserJet Enterprise 5700 supports native PDF printing.
- On a Windows build machine, install the .NET 10 SDK. The GitHub Actions build publishes the self-contained service package.

## Configure and install

Run PowerShell as Administrator:

```powershell
.\install-service.ps1 `
  -PublishDirectory .\publish `
  -ApiUrl https://elevate-print-server-test.elevatesocial.workers.dev `
  -PrinterUri 'ipp://192.168.50.2/ipp/print'
```

Use the printer's direct address, such as `ipp://192.168.50.2/ipp/print`. When updating an existing install, the installer reuses its saved Worker token, so it does not need to be pasted again. The configuration stays in `%ProgramData%\ElevatePrintAgent\agent.json`, readable only by Local System and local Administrators. The service starts automatically with restart recovery after failures. The old `-PrinterName` installer option is still accepted for upgrade compatibility but is no longer used.

## Supported settings

The agent sends the original PDF as an IPP `Print-Job`, along with paper size, orientation, copies, color, duplex, and page-range settings. This preserves the PDF page geometry and lets the HP printer's native PDF interpreter render it. Event Viewer > Windows Logs > Application records when the printer accepts the job. A successful IPP response confirms acceptance; confirm the paper physically printed at the device.

The agent deletes its local temporary file after each attempt. Cloud print files remain available for reprints for up to 30 days, after which scheduled cleanup removes them.
