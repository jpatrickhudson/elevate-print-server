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

- [`print-server-app/`](print-server-app/) — standalone Cloudflare app with its own D1/R2 bindings and migrations.
- [`windows-agent/`](windows-agent/) — Windows service source and NUC installation guide.

## Current implementation status

The test Cloudflare Worker and its separate D1 database are deployed. Its `/` endpoint is an API status response, not a staff UI. The system-level IPP queue on the Windows NUC, Windows/macOS printer installation, and print-history event reporting still need implementation and setup. Do not send staff to the test URL to print.

## Next setup steps

1. Set up an IPP/CUPS queue on the NUC and connect it to the HP over IPP.
2. Add the queue once on Windows and macOS computers; test printing from normal desktop applications.
3. Send recent print metadata from the NUC to the test Worker.
4. Add the agency dashboard connection later, after the print flow works.
5. Set up production resources separately after test sign-off.

The service records when the Windows spooler accepts a job. That status cannot guarantee that paper physically exited the printer.
