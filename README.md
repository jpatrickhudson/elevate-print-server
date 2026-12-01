# Elevate Print Server

An independent print service for the office HP Color LaserJet Enterprise 5700. The intended staff workflow is a one-time Windows or Mac client installation that adds the printer to the system. After that, people print from any app's normal print dialog. A Windows service on the NUC receives the jobs and prints them locally. Cloudflare stores print history metadata; staff do not use a browser print portal.

## Separate applications

| Part | Runs where | Owns |
| --- | --- | --- |
| Print Server API | Its own Cloudflare Worker | Recent print records and dashboard API |
| Print client | Installed once on each Windows PC or Mac | Adds the OS printer queue, handles a one-time user sign-in, securely forwards print jobs |
| NUC print service | Windows 11 Pro NUC | Receives queued jobs, prints through the HP driver, reports print history |
| Elevate agency app | Its existing separate deployment | Optional future dashboard connection; not used for login |

The Print Server and agency app remain separately deployed and maintained. The print client will send jobs to the NUC, which reports print history to the separate Cloudflare API. Users sign in once in the client; printing itself uses the normal system dialog.

## Source layout

- [`print-server-app/`](print-server-app/) — standalone Cloudflare API with its own D1 database.
- [`windows-agent/`](windows-agent/) — Windows service for the NUC.
- `print-client/` — planned native Windows and macOS installers that create the system printer queue.

## Current implementation status

The test Cloudflare Worker is an API only; its `/` endpoint is not a staff interface. The Windows NUC agent source exists, but the current API does not yet provide the print queue endpoints it needs. The system-wide Windows/macOS print client has not been built. No end-to-end printing is available yet; do not send staff to the test URL to print.

## Next setup steps

1. Build the Windows and macOS client installers, including their OS printer integration.
2. Connect the clients to the Windows NUC service using the local Print Server login.
3. Install the client on one Windows PC and one Mac and test printing from normal desktop applications.
4. Finish recent-history API access for the agency dashboard after the print flow works.
5. Set up production resources separately after test sign-off.

The service records when Windows accepts a job into the HP queue. That status does not verify that paper physically exited the printer.
