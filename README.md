# Elevate Print Server

Custom, separately maintained printing software for the office HP Color LaserJet Enterprise 5700. The intended workflow is to install a client on each Windows PC and Mac, sign in once, and select the printer from any app's normal system print dialog. A Windows 11 Pro NUC receives and prints the jobs. The Cloudflare Worker stores queued job files and print history; it is API-only and is not the agency app.

## Components

- [`print-server-app/`](print-server-app/) — standalone Cloudflare API, authentication, job queue, and print-history API.
- [`windows-agent/`](windows-agent/) — Windows background service on the NUC; converts and prints jobs through the installed HP Windows queue.
- [`windows-client/`](windows-client/) — Windows tray app with a loopback IPP listener and system printer queue.
- [`mac-client/`](mac-client/) — Mac sign-in app, loopback IPP gateway, CUPS queue, and printer installer.
- `elevate-integration/` — separate agency app connector; optional and not used for Print Server login.

## Current status

The API, Mac client, Windows client, NUC agent, and agency dashboard connector are implemented as separate components. The Mac app builds on this development Mac. Windows binaries must be built on Windows, and the queues still need a real print test against the office NUC and printer before staff rollout. Staff choose the installed printer from the normal system print dialog. There is no web print portal and no Ubuntu distribution.

The clients install a loopback-only IPP queue so the printer appears in each operating system's print dialog. Each client signs in with a local Print Server username and password. The NUC polls the cloud queue over outbound HTTPS and submits jobs to its installed HP queue.

The Print Server and agency app remain separately deployed and separately maintained. The agency dashboard can read recent job records through a server-side API token; staff login remains local to the Print Server. The NUC reports that Windows accepted a job into the HP queue, which does not confirm that paper physically exited the printer.

## Test deployment setup

The test API is deployed at `https://elevate-print-server-test.elevatesocial.workers.dev`. Its D1 schema is migrated and its R2 bucket is bound. Use the setup code provided privately with this deployment only for creating the first staff accounts. The NUC agent token is separate and is entered during agent installation. Do not put any of these values in source control.

Desktop packages are built by **Build desktop print clients** in GitHub Actions. Run the workflow, then download `elevate-print-windows` for the Windows app and NUC service, and `elevate-print-macos` for Macs. The Windows client and service need a Windows build runner; the Mac app can also be built locally using the instructions in [`mac-client/README.md`](mac-client/README.md).

See [`TEST-DEPLOYMENT.md`](TEST-DEPLOYMENT.md) for the NUC and workstation installation steps.

The NUC must have the HP printer installed as a Windows printer queue, plus SumatraPDF and Ghostscript. LibreOffice is needed only when the service is configured to accept Office document files. Follow [`windows-agent/README.md`](windows-agent/README.md) to install the service. Install [`windows-client/`](windows-client/) on each Windows workstation, then sign in and add the queue. The dashboard connector is source-only in [`elevate-integration/`](elevate-integration/); configuring the separate agency app requires its own release and the Print Server API token.
