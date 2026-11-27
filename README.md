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

The standalone print app and Windows agent are implemented. The NUC agent sends its heartbeat even while idle. The print app's typecheck and production build succeeded locally. The private source repository is [jpatrickhudson/elevate-print-server](https://github.com/jpatrickhudson/elevate-print-server). The test Worker is deployed and its `/healthz` endpoint responds successfully; its D1/R2 resources and migrations are separate from agency resources. Sign-in and dashboard integration are not ready until the agency OIDC issuer and test client are connected.

## Next setup steps

1. Deploy the agency OIDC issuer and read-only dashboard connection through the agency app's own repository and release process.
2. Register the Print Server test OAuth client and replace the pending test client settings in the Print Server Worker.
3. Configure the agency test dashboard proxy with the Print Server API token.
4. Install the Windows service on the NUC against the test Worker and run an end-to-end print. Verify the agency dashboard shows the print record.
5. Set up production resources separately after test sign-off.

The service records when the Windows spooler accepts a job. That status cannot guarantee that paper physically exited the printer.
