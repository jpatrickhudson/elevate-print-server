# Elevate Print Agent

The Windows 11 Pro NUC runs this single service. It polls Elevate over outbound HTTPS and sends print-ready PDF directly to the HP printer over IPP. The NUC needs no HP driver, shared Windows queue, or document-conversion programs.

## NUC prerequisites

- Reserve a stable IP address or hostname for the HP printer and confirm that IPP printing is enabled. Its standard queue address is `ipp://PRINTER-ADDRESS/ipp/print`.
- On a Windows build machine, install the .NET 10 SDK and publish this project with `dotnet publish -c Release -r win-x64 --self-contained false`.
- The published service includes the .NET runtime. No additional runtime or print helper is installed on the NUC.

## Configure and install

Run PowerShell as Administrator:

```powershell
.\install-service.ps1 `
  -PublishDirectory .\bin\Release\net10.0-windows\win-x64\publish `
  -ApiUrl https://elevate-print-server-test.elevatesocial.workers.dev `
  -PrinterUri 'ipp://192.168.1.50/ipp/print'
```

The installer prompts for the Worker token without echoing it, writes configuration to `%ProgramData%\ElevatePrintAgent\agent.json`, restricts access to Local System and local Administrators, and registers the service to start automatically with restart recovery after failures. Keep the agent token private; rotate it in Cloudflare and on the NUC together.

## Supported settings

The agent submits PDF directly using IPP 2.0 and sends copy count, color, duplex, paper size, and orientation with the job. The HP printer's own IPP response determines whether the job was accepted. A successful response still cannot guarantee that paper physically exited the printer.

The agent deletes its local temporary file after each attempt. Failed cloud files are retained for troubleshooting for up to 24 hours; successful file objects are deleted by Elevate after printer acceptance.
