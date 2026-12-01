# Elevate Print Agent

The Windows 11 Pro NUC runs this service and polls Elevate over outbound HTTPS. It does not accept inbound connections and does not share the Windows printer queue with client computers.

## NUC prerequisites

- Install the HP Color LaserJet Enterprise 5700 driver and add the printer as a Windows queue. Use the exact queue name shown in **Settings → Bluetooth & devices → Printers & scanners**.
- Install SumatraPDF (command-line PDF printing) and Ghostscript (conversion of PostScript jobs to PDF). LibreOffice is only needed if direct Office-document uploads are enabled.
- On a Windows build machine, install the .NET 10 SDK and publish this project with `dotnet publish -c Release -r win-x64 --self-contained false`.
- On the NUC, install the .NET 10 x64 Runtime. The SDK is only needed on the machine that builds the service.
- Install SumatraPDF for all users so the Local System service can access it, and confirm the executable path below. Install LibreOffice for all users as well.

## Configure and install

Run PowerShell as Administrator:

```powershell
.\install-service.ps1 `
  -PublishDirectory .\bin\Release\net10.0-windows\win-x64\publish `
  -ApiUrl https://elevate-print-server-test.elevatesocial.workers.dev `
  -PrinterQueueName 'HP Color LaserJet Enterprise 5700' `
  -SumatraPath 'C:\Program Files\SumatraPDF\SumatraPDF.exe' `
  -LibreOfficePath 'C:\Program Files\LibreOffice\program\soffice.exe' `
  -GhostscriptPath 'C:\Program Files\gs\gs10.06.0\bin\gswin64c.exe'
```

The installer prompts for the Worker token without echoing it, writes configuration to `%ProgramData%\ElevatePrintAgent\agent.json`, restricts access to Local System and local Administrators, and registers the service to start automatically with restart recovery after failures. Keep the agent token private; rotate it in Cloudflare and on the NUC together. The service runs as Local System and needs access to the printer queue and the conversion executables.

## Supported settings

The agent maps page range, copies, collation, color/grayscale, simplex/duplex, paper size, and tray selection to SumatraPDF's silent print interface. Mac jobs arrive as PostScript and Ghostscript converts them to PDF before printing. Orientation is handled as a 90-degree rotation for landscape jobs. The HP driver must expose the requested media and tray. A job is marked **Submitted** after SumatraPDF reports that Windows accepted it; this does not prove the pages physically exited the printer.

The agent deletes its local temporary file after each attempt. Failed cloud files are retained for troubleshooting for up to 24 hours; successful file objects are deleted by Elevate after queue submission.
