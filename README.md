# Elevate Print Server

An independent print queue for the office HP Color LaserJet Enterprise 5700. Team members use a small web app from Windows or macOS, create a Print Server email-and-password account, and submit documents over HTTPS. A Windows service on the always-on NUC polls the queue, prints locally, and reports job outcomes. An agency dashboard connection can be added later.

## Separate applications

| Part | Runs where | Owns |
| --- | --- | --- |
| Print Server web app | Its own Cloudflare Worker | Login session, print queue, temporary print files, print history, API |
| Windows print agent | Windows 11 Pro NUC | Outbound queue polling, printer communication, local document conversion |
| Elevate agency app | Its existing separate deployment | Optional future dashboard connection; not used for login |

The apps do not share a Worker, database, print files, or release pipeline. Print Server has its own local accounts for now. Separate bearer tokens protect the NUC queue and the optional agency read-only API.

## Source layout

- [`print-server-app/`](print-server-app/) — standalone Cloudflare app with its own D1/R2 bindings and migrations.
- [`windows-agent/`](windows-agent/) — Windows service source and NUC installation guide.

## Current implementation status

The standalone print app and Windows agent are implemented. The NUC agent sends its heartbeat even while idle. The private source repository is [jpatrickhudson/elevate-print-server](https://github.com/jpatrickhudson/elevate-print-server). The test Worker is deployed and its `/healthz` endpoint responds successfully; its D1/R2 resources and migrations are separate from agency resources. Local Print Server sign-in is being enabled; agency login and dashboard integration are deferred.

## Next setup steps

1. Create a local Print Server account in the test app.
2. Install the Windows service on the NUC against the test Worker and run an end-to-end print.
3. Add an agency dashboard connection later if needed.
4. Set up production resources separately after test sign-off.

The service records when the Windows spooler accepts a job. That status cannot guarantee that paper physically exited the printer.
