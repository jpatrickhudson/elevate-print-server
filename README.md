# Elevate Print Server

An independent print service for the office HP Color LaserJet Enterprise 5700. The intended staff workflow is the native Windows or macOS print dialog from any app. The NUC will host an IPP printer queue and send jobs to the HP; Cloudflare will store print history metadata. Staff will not use a browser print portal.

## Separate applications

| Part | Runs where | Owns |
| --- | --- | --- |
| Print Server API | Its own Cloudflare Worker | Recent print records and dashboard API |
| NUC print service | Windows 11 Pro NUC with a Linux IPP/CUPS service | Office network printer queue, delivery to HP, print event reporting |
| Elevate agency app | Its existing separate deployment | Optional future dashboard connection; not used for login |

The Print Server and agency app remain separately deployed and maintained. IPP will carry print jobs over the office LAN; the NUC will use a separate bearer token to report print history to Cloudflare. The printer queue will be limited to the office network so users do not have to sign in for every print job.

## Source layout

- [`print-server-app/`](print-server-app/) — standalone Cloudflare API with its own D1 database.
- [`windows-agent/`](windows-agent/) — legacy browser-queue agent, retained for reference and not used by the new system-print workflow.
- [`nuc-ipp/`](nuc-ipp/) — CUPS/IPP setup for the NUC, native Windows/macOS queue setup, and print-history collector.

## Current implementation status

The test Cloudflare Worker is an API only; its `/` endpoint is not a staff interface. The IPP queue setup, history collector, and metadata receiver are implemented in source, and the D1 history migration is applied. The NUC itself still needs setup, and Windows/macOS client queues still need installation and a real print test. Do not send staff to the test URL to print.

## Next setup steps

1. Set up an IPP/CUPS queue on the NUC and connect it to the HP over IPP.
2. Add the queue once on Windows and macOS computers; test printing from normal desktop applications.
3. Install the NUC print-history collector and confirm recent job events reach the test API.
4. Add an authenticated recent-history API for the agency dashboard later, after the print flow works.
5. Set up production resources separately after test sign-off.

The service records jobs reported as completed by the CUPS queue. That status does not verify that paper physically exited the printer.
