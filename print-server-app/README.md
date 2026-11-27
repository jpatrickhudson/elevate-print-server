# Elevate Print Server app

This folder is the independently deployed web/API application. It must be deployed using its own Cloudflare Worker config; do not copy its routes or bindings into the agency app.

## What it does

- Uses the agency app as an OpenID Connect identity provider. Print Server retains a separate session and account mapping.
- Stores queued document objects in this app's R2 bucket and job metadata in this app's D1 database.
- Gives users their own print history and lets the agency app read recent team history via a read-only, bearer-protected endpoint.
- Accepts queue polling and status updates from the NUC using a different bearer secret.
- Accepts PDF, DOCX, XLSX, PPTX, JPG, and PNG files up to 50 MB. Print history is removed after 90 days; failed documents are retained for up to 24 hours.

## Local development

Install dependencies from this folder, then use the project's `dev` script. Local development requires local values for `APP_BASE_URL`, `BETTER_AUTH_SECRET`, `AGENCY_OIDC_DISCOVERY_URL`, `AGENCY_OIDC_CLIENT_ID`, `AGENCY_OIDC_CLIENT_SECRET`, `PRINT_AGENT_TOKEN`, and `PRINT_AGENCY_API_TOKEN`, plus local D1 and R2 bindings. OIDC sign-in requires a callback registered with the agency identity provider; use a separate development OAuth client and callback for local use.

Apply `migrations/0001_auth.sql` and `migrations/0002_print_jobs.sql` to the Print Server D1 database only. Do not reuse the agency app's database.

## Test deployment

`cloudflare.config.ts` selects names ending in `-test` when the CLI is run in test mode. The test URL defaults to `https://elevate-print-server-test.elevatesocial.workers.dev`; confirm the actual Workers subdomain in the intended Cloudflare account before registering callbacks. Production uses separate names and intentionally requires an explicit agency discovery URL.

1. Install the Cloudflare `cf` CLI and dependencies, authenticate to the intended Cloudflare account, and review `cloudflare.config.ts` before creating resources.
2. Create/deploy in test mode from this folder. Confirm the Worker, D1 database, and R2 bucket names have the `-test` suffix.
3. Apply the two migrations to the test Print Server database. Do not point test setup at production resources.
4. Add Worker secrets/bindings: `BETTER_AUTH_SECRET`, `AGENCY_OIDC_CLIENT_SECRET`, `PRINT_AGENT_TOKEN`, and `PRINT_AGENCY_API_TOKEN`. Configure `AGENCY_OIDC_CLIENT_ID`, `AGENCY_OIDC_DISCOVERY_URL`, and `APP_BASE_URL` to the test values. Generate independent random values for each bearer/auth secret.
5. Register an agency OIDC client whose exact redirect URI is `https://<test-print-host>/api/auth/callback/agency`. Save its client ID/secret only in the test Print Server Worker. Use scopes `openid profile email elevate.print`.
6. Configure the agency app's test proxy with `PRINT_SERVER_API_URL` and `PRINT_SERVER_API_TOKEN`, where the token matches this Worker’s `PRINT_AGENCY_API_TOKEN`.
7. Install the Windows print agent with the test Worker URL and the independent `PRINT_AGENT_TOKEN`. Confirm `/healthz`, sign-in, the NUC idle heartbeat, upload, print completion/failure, and agency dashboard display.

Never put secrets in source control or in `NEXT_PUBLIC_*` variables. The only public URL is the print desk link. The agency API token and NUC token must differ.

## Queue status meanings

- `queued`: stored and awaiting NUC pickup.
- `printing`: claimed by the NUC; this is not proof that the printer accepted it.
- `submitted`: Windows accepted the job into its printer queue.
- `failed`: the agent reported an error. The app keeps the source file for up to 24 hours for troubleshooting.

The service does not report physical page output or printer counter readings.
