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

The test Worker is deployed at `https://elevate-print-server-test.elevatesocial.workers.dev`. Its `/healthz` endpoint is verified. Its dedicated `elevate-print-test-db` D1 database and `elevate-print-test-files` R2 bucket are created, and both migrations are applied. OIDC client registration and the agency dashboard proxy are still pending, so sign-in and real print jobs are not ready yet.

1. Deploy the agency OIDC issuer and apply its schema through the agency app's own test release process.
2. Register an agency OIDC client with the exact redirect URI `https://elevate-print-server-test.elevatesocial.workers.dev/api/auth/callback/agency`. Set the test Worker bindings `AGENCY_OIDC_CLIENT_ID` and `AGENCY_OIDC_CLIENT_SECRET` to this client and its secret. Use scopes `openid profile email elevate.print`.
3. Configure the agency test proxy with `PRINT_SERVER_API_URL` and a separate `PRINT_SERVER_API_TOKEN` matching this Worker's `PRINT_AGENCY_API_TOKEN`.
4. Install the Windows print agent with the test Worker URL and this Worker's separate `PRINT_AGENT_TOKEN`. Confirm sign-in, idle heartbeat, upload, print completion/failure, and agency dashboard display.
5. Apply the same resource separation and use fresh credentials for production only after test sign-off.

Never put secrets in source control or in `NEXT_PUBLIC_*` variables. The only public URL is the print desk link. The agency API token and NUC token must differ.

## Queue status meanings

- `queued`: stored and awaiting NUC pickup.
- `printing`: claimed by the NUC; this is not proof that the printer accepted it.
- `submitted`: Windows accepted the job into its printer queue.
- `failed`: the agent reported an error. The app keeps the source file for up to 24 hours for troubleshooting.

The service does not report physical page output or printer counter readings.
