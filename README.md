# Elevate Print Server

Custom, separately maintained printing software for the office HP Color LaserJet Enterprise 5700. The intended workflow is to install a client on each Windows PC and Mac, sign in once, and select the printer from any app's normal system print dialog. A Windows 11 Pro NUC receives and prints the jobs. The Cloudflare Worker stores queued job files and print history; it is API-only and is not the agency app.

## Components

- [`print-server-app/`](print-server-app/) — standalone Cloudflare API, authentication, job queue, and print-history API.
- [`windows-agent/`](windows-agent/) — Windows background service on the NUC; forwards original PDFs directly to the HP printer over IPP.
- [`windows-client/`](windows-client/) — Windows tray app with a loopback IPP listener and system printer queue.
- [`mac-client/`](mac-client/) — Mac sign-in app, loopback IPP gateway, CUPS queue, and printer installer.
- `elevate-integration/` — separate agency app connector; optional and not used for Print Server login.

## Current status

The API, Mac client, Windows client, NUC agent, and agency dashboard connector are separate components. The native workstation apps include account access, print-job history, reprinting, and printer defaults. Staff still choose the installed queue from the normal system print dialog. Windows builds run in GitHub Actions; Mac builds run on macOS. A real office print test is still required before staff rollout. There is no web print portal and no Ubuntu distribution.

The clients install a loopback-only IPP queue so the printer appears in each operating system's print dialog. Each client signs in with a local Print Server username and password. The NUC runs one self-contained Windows service that polls the cloud queue and forwards the original PDF directly to the printer's IPP service. The NUC does not need a Windows printer queue or third-party PDF converter.

The Print Server and agency app remain separately deployed and separately maintained. The agency dashboard can read recent job records through a server-side API token; staff login remains local to the Print Server. The NUC reports when the printer accepts a job over IPP; confirm that paper physically exited the printer.

## Test deployment setup

The test API is deployed at `https://elevate-print-server-test.elevatesocial.workers.dev`. Its D1 schema is migrated and its R2 bucket is bound. Use the setup code provided privately with this deployment only for creating the first staff accounts. The NUC agent token is separate and is entered during agent installation. Do not put any of these values in source control.

Desktop packages are built by **Build desktop print clients** in GitHub Actions. Run the workflow, then download `elevate-print-windows` for the Windows app and NUC service, and `elevate-print-macos` for Macs. The Windows client and service need a Windows build runner; the Mac app can also be built locally using the instructions in [`mac-client/README.md`](mac-client/README.md).

See [`TEST-DEPLOYMENT.md`](TEST-DEPLOYMENT.md) for the NUC and workstation installation steps.

Install one program per machine: the Print Agent service on the NUC, and the Print Client on each Windows PC or Mac. The agent uses the configured printer IPP address and sends the original PDF directly, with no additional print or PDF software on the NUC. Follow [`windows-agent/README.md`](windows-agent/README.md) and [`TEST-DEPLOYMENT.md`](TEST-DEPLOYMENT.md). The dashboard connector is source-only in [`elevate-integration/`](elevate-integration/README.md); the separate agency app needs its own release.
