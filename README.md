# Elevate Print Server

An independent print queue for the office HP Color LaserJet Enterprise 5700. Team members use a small web app from Windows or macOS, sign in with their existing Elevate account, and submit documents over HTTPS. A Windows service on the always-on NUC polls the queue, prints locally, and reports job outcomes. Elevate reads recent job records from a read-only API for its dashboard.

## Separate applications

| Part | Runs where | Owns |
| --- | --- | --- |
| Print Server web app | Its own Cloudflare Worker | Login session, print queue, temporary print files, print history, API |
| Windows print agent | Windows 11 Pro NUC | Outbound queue polling, printer communication, local document conversion |
| Elevate agency app | Its existing separate deployment | Existing user identities, OIDC sign-in, dashboard display |

The apps do not share a Worker, database, print files, or release pipeline. OIDC provides shared sign-in. Separate bearer tokens protect the NUC queue and the agency read-only API.

## Source layout

- [`print-server-app/`](print-server-app/) — standalone Cloudflare app with its own D1/R2 bindings and migrations.
- [`windows-agent/`](windows-agent/) — Windows service source and NUC installation guide.

## Current implementation status

The standalone print app and Windows agent are implemented. The NUC agent sends its heartbeat even while idle. The print app's typecheck and production build succeeded locally. The separate agency OIDC issuer and dashboard integration are being prepared in the agency project and have their own release process. No print-server test Worker has been uploaded yet.

## Next setup steps

1. Follow the isolated Cloudflare setup in [`print-server-app/README.md`](print-server-app/README.md).
2. Deploy the agency OIDC issuer and read-only dashboard connection through the agency app's own repository and release process.
3. Deploy the Print Server test Worker with dedicated test D1 and R2 resources, then register its OIDC client and set its secrets.
4. Install the Windows service on the NUC against the test Worker and run an end-to-end print. Verify the agency dashboard shows the print record.
5. Set up production resources separately after test sign-off.

The service records when the Windows spooler accepts a job. That status cannot guarantee that paper physically exited the printer.
