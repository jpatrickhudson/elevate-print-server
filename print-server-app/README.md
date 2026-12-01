# Elevate Print Server app

This folder is the independently deployed web/API application. It must be deployed using its own Cloudflare Worker config; do not copy its routes or bindings into the agency app.

## What it does

- Uses local Print Server email-and-password accounts. It does not depend on the agency app for login.
- Stores queued document objects in this app's R2 bucket and job metadata in this app's D1 database.
- Gives users their own print history and lets the agency app read recent team history via a read-only, bearer-protected endpoint.
- Accepts queue polling and status updates from the NUC using a different bearer secret.
- Accepts PDF, DOCX, XLSX, PPTX, JPG, and PNG files up to 50 MB. Print history is removed after 90 days; failed documents are retained for up to 24 hours.

## Local development

Install dependencies from this folder, then use the project's `dev` script. Local development requires `APP_BASE_URL`, `BETTER_AUTH_SECRET`, `PRINT_AGENT_TOKEN`, and `PRINT_AGENCY_API_TOKEN`, plus local D1 and R2 bindings. Users can create an account with an email address and a password of at least 10 characters. Password recovery is not configured yet.

Apply `migrations/0001_auth.sql` and `migrations/0002_print_jobs.sql` to the Print Server D1 database only. Do not reuse the agency app's database.

## Test deployment

`cloudflare.config.ts` selects names ending in `-test` when the CLI is run in test mode. The test URL defaults to `https://elevate-print-server-test.elevatesocial.workers.dev`; production uses separate names.

The test Worker is deployed at `https://elevate-print-server-test.elevatesocial.workers.dev`. Its `/healthz` endpoint is verified. Its dedicated `elevate-print-test-db` D1 database and `elevate-print-test-files` R2 bucket are created, and both migrations are applied. Local Print Server accounts are used; agency login and dashboard integration are deferred.

1. Open the test Worker and create a local account with an email address and password.
2. Install the Windows print agent with the test Worker URL and this Worker's separate `PRINT_AGENT_TOKEN`. Confirm sign-in, idle heartbeat, upload, and print completion or failure.
3. Add an agency dashboard connection later if needed.
4. Set up production resources separately after test sign-off.

Never put secrets in source control or in `NEXT_PUBLIC_*` variables. The only public URL is the print desk link. The agency API token and NUC token must differ.

## Queue status meanings

- `queued`: stored and awaiting NUC pickup.
- `printing`: claimed by the NUC; this is not proof that the printer accepted it.
- `submitted`: Windows accepted the job into its printer queue.
- `failed`: the agent reported an error. The app keeps the source file for up to 24 hours for troubleshooting.

The service does not report physical page output or printer counter readings.
