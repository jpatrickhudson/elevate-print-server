# Agency dashboard connector

Optional source for the separately deployed Elevate agency app to show recent print activity. It calls the Print Server's read-only integration API from the agency server, protected by a dedicated bearer token. Staff authenticate to the Print Server using its own local email and password.

This folder does not deploy or host the Print Server, change agency authentication, or expose the API token to the browser. Copy the route, dashboard component, and server client into the agency app through its own release process. Set these agency app secrets there:

- `PRINT_SERVER_API_URL=https://elevate-print-server-test.elevatesocial.workers.dev`
- `PRINT_SERVER_API_TOKEN` to the value configured in the Print Server as `PRINT_AGENCY_API_TOKEN`

The route expects the agency app's existing `requireViewer()` helper and limits access to internal users. Add `PrintServerDashboard` to the intended agency dashboard page. The connector remains optional; printing works independently.
