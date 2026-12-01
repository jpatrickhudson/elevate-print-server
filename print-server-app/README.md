# Print Server API

This is the API for the separate custom Elevate Print Server. It has no staff-facing web interface. The agency application may read recent print records from the integration endpoint; it does not host or authenticate this service.

## API implemented

- `POST /api/auth/register` — creates a local print account when supplied the private setup code.
- `POST /api/auth/login`, `POST /api/auth/logout`, `GET /api/auth/me` — local email/password login and revocable 30-day bearer sessions.
- `POST /api/print/jobs` — accepts an authenticated print file and settings, stores the short-lived file in R2, and records the job in D1.
- `GET /api/print/jobs` — returns the signed-in user's recent jobs.
- `GET /api/print/agent/jobs/next`, `GET /api/print/agent/jobs/:id/file`, `POST /api/print/agent/jobs/:id/status`, `POST /api/print/agent/heartbeat` — NUC agent queue API, protected by the agent token.
- `GET /api/integration/v1/print-jobs` — recent job records for the separate agency app, protected by `PRINT_AGENCY_API_TOKEN`.

## Build status

The API account and queue flow is implemented. The Mac app adds a local IPP queue backed by its signed-in tray app; the Windows tray client adds a loopback IPP queue through the Microsoft class driver. Both clients submit jobs to the API, and the NUC agent polls and prints via the HP queue. The Windows client and agent must be built on Windows, then both queues need to be tested on the actual office devices.

## Cloudflare resources

Use a dedicated D1 database and R2 bucket for the Print Server. The test and production resources use separate names. Required secrets are `PRINT_AGENT_TOKEN`, `PRINT_SETUP_CODE`, and `PRINT_AGENCY_API_TOKEN`. Keep the agency token separate from user sessions and the NUC agent token.

Apply migrations `0001_auth.sql` through `0004_local_accounts.sql` to the Print Server D1 database. The Worker keeps job files in R2 for at most 24 hours and retains job metadata for 90 days. The root URL is a service response, not a login page or print portal.

Local accounts are created with the setup code; tell staff to use the same password rules as elsewhere in the organization and share the setup code through a private channel. User sessions are stored as hashes and can be revoked by signing out.
