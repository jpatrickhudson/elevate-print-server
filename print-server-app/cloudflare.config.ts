import { bindings, defineConfig, triggers } from "cf/config";
import * as entrypoint from "./src/index.ts" with { type: "cf-worker" };

export default defineConfig(({ mode }) => {
  const production = mode === "production";
  const suffix = production ? "" : "-test";
  const workersHost = `https://elevate-print-server${suffix}.elevatesocial.workers.dev`;
  const appBaseUrl = process.env.PRINT_SERVER_APP_BASE_URL ??
    (mode === "development" ? "http://localhost:8787" : workersHost);
  const agencyDiscoveryUrl = process.env.AGENCY_OIDC_DISCOVERY_URL ??
    (production ? "" : "https://elevate-social-workspace-test.elevatesocial.workers.dev/.well-known/openid-configuration/api/auth");

  return {
    worker: {
      name: `elevate-print-server${suffix}`,
      compatibilityDate: "2026-11-27",
      entrypoint,
      compatibilityFlags: ["nodejs_compat"],
      observability: { enabled: true, traces: { enabled: true } },
      triggers: [triggers.scheduled({ schedule: "0 * * * *" })],
      env: {
        DB: bindings.d1({ name: `elevate-print${suffix}-db` }),
        PRINT_FILES: bindings.r2({ name: `elevate-print${suffix}-files` }),
        APP_BASE_URL: bindings.text(appBaseUrl),
        AGENCY_OIDC_DISCOVERY_URL: bindings.text(agencyDiscoveryUrl),
        AGENCY_OIDC_CLIENT_ID: bindings.text(process.env.AGENCY_OIDC_CLIENT_ID ?? ""),
        AGENCY_OIDC_CLIENT_SECRET: bindings.secret(),
        BETTER_AUTH_SECRET: bindings.secret(),
        PRINT_AGENT_TOKEN: bindings.secret(),
        PRINT_AGENCY_API_TOKEN: bindings.secret(),
      },
    },
  };
});
