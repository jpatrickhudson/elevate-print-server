# Elevate Print Server app

This folder is the independently deployed Cloudflare API. It must be deployed using its own Worker config; do not copy its routes or bindings into the agency app. The Worker is not the staff print interface.

## What it does

- The current test deployment has a status endpoint and legacy queue APIs; the target system printer flow is an office IPP queue hosted on the NUC.
- Recent print metadata will be stored in this app's D1 database and can later be read by the agency dashboard API.
- The NUC will report to this service using a bearer secret. No agency login or dashboard connection is enabled at this stage.
- Accepts PDF, DOCX, XLSX, PPTX, JPG, and PNG files up to 50 MB. Print history is removed after 90 days; failed documents are retained for up to 24 hours.

## Local development

Install dependencies from this folder, then use the project's `dev` script. Local development requires `APP_BASE_URL`, `BETTER_AUTH_SECRET`, and `PRINT_AGENT_TOKEN`, plus local D1 and R2 bindings.

Apply `migrations/0001_auth.sql` and `migrations/0002_print_jobs.sql` to the Print Server D1 database only. Do not reuse the agency app's database.

## Test deployment

`cloudflare.config.ts` selects names ending in `-test` when the CLI is run in test mode. The test URL defaults to `https://elevate-print-server-test.elevatesocial.workers.dev`; production uses separate names.

The test Worker is deployed at `https://elevate-print-server-test.elevatesocial.workers.dev`. Its `/healthz` endpoint is verified. Its dedicated `elevate-print-test-db` D1 database and `elevate-print-test-files` R2 bucket are created, and both migrations are applied. Local Print Server accounts are used; agency login and dashboard integration are deferred.

1. Configure the NUC-hosted IPP queue and verify Windows/macOS can submit jobs from native print dialogs.
2. Implement and configure NUC-to-Worker print event reporting with this Worker's `PRINT_AGENT_TOKEN`.
3. Add an agency dashboard connection separately if needed.
4. Set up production resources separately after test sign-off.

Never put secrets in source control or in `NEXT_PUBLIC_*` variables. The only public URL is the print desk link.

## Queue status meanings

- `queued`: stored and awaiting NUC pickup.
- `printing`: claimed by the NUC; this is not proof that the printer accepted it.
- `submitted`: Windows accepted the job into its printer queue.
- `failed`: the agent reported an error. The app keeps the source file for up to 24 hours for troubleshooting.

The service does not report physical page output or printer counter readings.
