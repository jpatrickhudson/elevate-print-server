import { bindings, defineConfig, triggers } from "cf/config";
import * as entrypoint from "./src/index.ts" with { type: "cf-worker" };

export default defineConfig(({ mode }) => {
  const production = mode === "production";
  const suffix = production ? "" : "-test";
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
        PRINT_AGENT_TOKEN: bindings.secret(),
      },
    },
  };
});
