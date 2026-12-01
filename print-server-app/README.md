# Elevate Print Server app

This folder is the independently deployed Cloudflare API. It must be deployed using its own Worker config; do not copy its routes or bindings into the agency app. The Worker is not the staff print interface.

## What it does

- Provides a health endpoint and an authenticated print-event receiver; it has no browser sign-in or print portal.
- Stores received print-history metadata in its dedicated D1 database.
- The native client login, document queue endpoints, and NUC file-polling endpoints still need implementation. The agency dashboard read endpoint is also deferred.
- Print history is intended to be removed after 90 days.

## Local development

Install dependencies from this folder, then use the project's `dev` script. Local development requires a local D1 binding and `PRINT_AGENT_TOKEN`.

For the IPP workflow, apply `migrations/0003_ipp_print_history.sql` to the Print Server D1 database only. The earlier auth and cloud-file queue tables are retained but no longer used by this flow. Do not reuse the agency app's database.

## Test deployment

`cloudflare.config.ts` selects names ending in `-test` when the CLI is run in test mode. The test URL defaults to `https://elevate-print-server-test.elevatesocial.workers.dev`; production uses separate names.

The test Worker is deployed at `https://elevate-print-server-test.elevatesocial.workers.dev`. Its `/healthz` endpoint is verified, and migration `0003_ipp_print_history.sql` is applied to `elevate-print-test-db`. The test Worker receives print metadata only; staff must use the NUC's system printer queue, not this URL.

1. Configure the NUC-hosted IPP queue and verify Windows/macOS can submit jobs from native print dialogs.
2. Install the NUC print-history collector with this Worker's `PRINT_AGENT_TOKEN`; it reports job metadata, not document contents.
3. Add an authenticated agency dashboard read endpoint separately if needed.
4. Set up production resources separately after test sign-off.

Never put secrets in source control or in browser-visible variables. The test Worker URL is for service/API use, not staff printing.

The service records completion reported by CUPS. This is an operating-system print status and does not confirm the printer physically output every page.
