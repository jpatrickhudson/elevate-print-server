import { Hono } from "hono";
import type { AppEnv, Bindings } from "./types";

const AGENT_ID = "office-printer";
const HISTORY_DAYS = 90;
const app = new Hono<AppEnv>();

app.get("/", (context) => context.json({ service: "elevate-print-server", userInterface: false }));
app.get("/healthz", (context) => context.json({ ok: true, service: "elevate-print-server" }));

app.post("/api/print/agent/heartbeat", async (context) => {
  if (!(await hasBearer(context.env.PRINT_AGENT_TOKEN, context.req.header("authorization")))) {
    return context.json({ error: "Unauthorized print agent." }, 401);
  }
  const now = Date.now();
  await context.env.DB.prepare(
    `INSERT INTO print_agent_status (id, last_seen_at) VALUES (?1, ?2)
     ON CONFLICT(id) DO UPDATE SET last_seen_at=excluded.last_seen_at`,
  ).bind(AGENT_ID, now).run();
  return context.json({ ok: true });
});

app.post("/api/print/agent/ipp-events", async (context) => {
  if (!(await hasBearer(context.env.PRINT_AGENT_TOKEN, context.req.header("authorization")))) {
    return context.json({ error: "Unauthorized print agent." }, 401);
  }
  const body = await context.req.json<Record<string, unknown>>().catch(() => null);
  if (!body || typeof body.eventId !== "string" || body.eventId.length < 1 || body.eventId.length > 200 ||
      typeof body.printerName !== "string" || typeof body.userName !== "string" ||
      typeof body.documentName !== "string" || typeof body.status !== "string" ||
      (body.status !== "completed" && body.status !== "failed") ||
      typeof body.cupsJobId !== "number" || !Number.isSafeInteger(body.cupsJobId) ||
      typeof body.pages !== "number" || !Number.isSafeInteger(body.pages) ||
      typeof body.completedAt !== "number" || !Number.isSafeInteger(body.completedAt)) {
    return context.json({ error: "Invalid print event." }, 400);
  }

  const now = Date.now();
  await context.env.DB.prepare(
    `INSERT INTO ipp_print_history
       (event_id, cups_job_id, printer_name, user_name, document_name, client_host, pages, status, error_message, completed_at, created_at)
     VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11)
     ON CONFLICT(event_id) DO UPDATE SET
       printer_name=excluded.printer_name, user_name=excluded.user_name, document_name=excluded.document_name,
       client_host=excluded.client_host, pages=excluded.pages, status=excluded.status,
       error_message=excluded.error_message, completed_at=excluded.completed_at`,
  ).bind(
    body.eventId,
    body.cupsJobId,
    body.printerName.slice(0, 128),
    body.userName.slice(0, 128),
    body.documentName.slice(0, 255),
    typeof body.clientHost === "string" ? body.clientHost.slice(0, 255) : null,
    Math.max(0, Math.min(body.pages, 1_000_000)),
    body.status,
    typeof body.errorMessage === "string" ? body.errorMessage.slice(0, 500) : null,
    body.completedAt,
    now,
  ).run();
  await context.env.DB.prepare(
    `INSERT INTO print_agent_status (id, last_seen_at) VALUES (?1, ?2)
     ON CONFLICT(id) DO UPDATE SET last_seen_at=excluded.last_seen_at`,
  ).bind(AGENT_ID, now).run();
  return context.json({ ok: true });
});

export default {
  fetch: app.fetch,
  async scheduled(_controller: ScheduledController, env: Bindings) {
    await env.DB.prepare(`DELETE FROM ipp_print_history WHERE completed_at < ?1`)
      .bind(Date.now() - HISTORY_DAYS * 86_400_000).run();
  },
};

async function hasBearer(expected: string, authorization: string | undefined) {
  const provided = authorization?.match(/^Bearer\s+(.+)$/i)?.[1]?.trim();
  if (!expected || !provided) return false;
  const encoder = new TextEncoder();
  const [leftDigest, rightDigest] = await Promise.all([
    crypto.subtle.digest("SHA-256", encoder.encode(expected)),
    crypto.subtle.digest("SHA-256", encoder.encode(provided)),
  ]);
  const left = new Uint8Array(leftDigest);
  const right = new Uint8Array(rightDigest);
  let difference = 0;
  for (let i = 0; i < left.length; i += 1) difference |= left[i] ^ right[i];
  return difference === 0;
}
