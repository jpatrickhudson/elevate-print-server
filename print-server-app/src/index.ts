import { Hono } from "hono";
import { cors } from "hono/cors";
import { createMiddleware } from "hono/factory";
import type { AppEnv, Bindings, PrintOptions, PrintUser } from "./types";

const app = new Hono<AppEnv>();
const MAX_UPLOAD_BYTES = 30 * 1024 * 1024;
const SESSION_DAYS = 30;
// Cloudflare Workers WebCrypto currently supports up to 100,000 PBKDF2 iterations.
const PASSWORD_ITERATIONS = 100_000;
const requireUser = createMiddleware<AppEnv>(async (context, next) => {
  const token = context.req.header("authorization")?.match(/^Bearer\s+(.+)$/i)?.[1]?.trim();
  if (!token) return context.json({ error: "Sign in required." }, 401);
  const tokenHash = await sha256Hex(token);
  const row = await context.env.DB.prepare(
    `SELECT s.id AS session_id, u.id, u.email, u.name FROM print_sessions s
     JOIN user u ON u.id = s.user_id JOIN print_users p ON p.id = u.id
     WHERE s.token_hash = ?1 AND s.expires_at > ?2 AND p.disabled = 0`,
  ).bind(tokenHash, Date.now()).first<{ session_id: string; id: string; email: string; name: string }>();
  if (!row) return context.json({ error: "Sign in required." }, 401);
  context.set("sessionId", row.session_id);
  context.set("user", { id: row.id, email: row.email, name: row.name });
  await next();
});
const requireAgent = createMiddleware<AppEnv>(async (context, next) => {
  if (!(await hasBearer(context.env.PRINT_AGENT_TOKEN, context.req.header("authorization")))) return context.json({ error: "Unauthorized print agent." }, 401);
  await next();
});

app.use("/*", cors({ origin: "*", allowMethods: ["GET", "POST", "OPTIONS"], allowHeaders: ["Authorization", "Content-Type"] }));
app.get("/", (context) => context.json({ service: "elevate-print-server", userInterface: false }));
app.get("/healthz", (context) => context.json({ ok: true, service: "elevate-print-server" }));

// One shared setup code controls account creation. It is never used to sign in.
app.post("/api/auth/register", async (context) => {
  const body = await context.req.json<Record<string, unknown>>().catch(() => null);
  if (!body || typeof body.email !== "string" || typeof body.name !== "string" || typeof body.password !== "string" || typeof body.setupCode !== "string") {
    return context.json({ error: "Provide name, email, password, and setupCode." }, 400);
  }
  if (!(await constantTimeEqual(context.env.PRINT_SETUP_CODE, body.setupCode))) return context.json({ error: "Invalid setup code." }, 403);
  const email = body.email.trim().toLowerCase();
  const name = body.name.trim();
  const password = body.password;
  if (!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email) || email.length > 254) return context.json({ error: "Enter a valid email address." }, 400);
  if (!name || name.length > 120) return context.json({ error: "Name must be between 1 and 120 characters." }, 400);
  if (password.length < 10 || password.length > 128) return context.json({ error: "Password must be 10 to 128 characters." }, 400);

  const existing = await context.env.DB.prepare("SELECT id FROM user WHERE email = ?1 COLLATE NOCASE").bind(email).first<{ id: string }>();
  if (existing) return context.json({ error: "An account with that email already exists." }, 409);
  const userId = crypto.randomUUID();
  const now = Date.now();
  const salt = crypto.getRandomValues(new Uint8Array(16));
  const passwordHash = await hashPassword(password, salt);
  try {
    await context.env.DB.batch([
      context.env.DB.prepare("INSERT INTO user (id, name, email, emailVerified, image, createdAt, updatedAt) VALUES (?1, ?2, ?3, 0, NULL, ?4, ?4)").bind(userId, name, email, now),
      context.env.DB.prepare("INSERT INTO print_users (id, email, name, password_salt, password_hash, created_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6)").bind(userId, email, name, toBase64(salt), toBase64(passwordHash), now),
    ]);
  } catch {
    return context.json({ error: "Could not create account. The email may already be registered." }, 409);
  }
  return context.json({ ok: true, user: { id: userId, email, name } }, 201);
});

app.post("/api/auth/login", async (context) => {
  const body = await context.req.json<{ email?: unknown; password?: unknown }>().catch(() => null);
  if (!body || typeof body.email !== "string" || typeof body.password !== "string") return context.json({ error: "Provide email and password." }, 400);
  const email = body.email.trim().toLowerCase();
  const user = await context.env.DB.prepare(
    `SELECT u.id, u.email, u.name, p.password_salt, p.password_hash, p.disabled
     FROM user u JOIN print_users p ON p.id = u.id WHERE p.email = ?1 COLLATE NOCASE`,
  ).bind(email).first<{ id: string; email: string; name: string; password_salt: string; password_hash: string; disabled: number }>();
  if (!user || user.disabled || !(await verifyPassword(body.password, user.password_salt, user.password_hash))) {
    return context.json({ error: "Email or password is incorrect." }, 401);
  }
  const token = toBase64Url(crypto.getRandomValues(new Uint8Array(32)));
  const sessionId = crypto.randomUUID();
  const expiresAt = Date.now() + SESSION_DAYS * 86_400_000;
  await context.env.DB.prepare("INSERT INTO print_sessions (id, user_id, token_hash, expires_at, created_at) VALUES (?1, ?2, ?3, ?4, ?5)")
    .bind(sessionId, user.id, await sha256Hex(token), expiresAt, Date.now()).run();
  return context.json({ token, expiresAt, user: { id: user.id, email: user.email, name: user.name } });
});

app.post("/api/auth/logout", requireUser, async (context) => {
  await context.env.DB.prepare("DELETE FROM print_sessions WHERE id = ?1").bind(context.get("sessionId")).run();
  return context.json({ ok: true });
});

app.get("/api/auth/me", requireUser, (context) => context.json({ user: context.get("user") }));

app.post("/api/print/jobs", requireUser, async (context) => {
  const form = await context.req.formData().catch(() => null);
  const file = form?.get("file");
  if (!(file instanceof File)) return context.json({ error: "A file is required." }, 400);
  if (file.size < 1 || file.size > MAX_UPLOAD_BYTES) return context.json({ error: "Print files must be 30 MB or smaller." }, 413);
  const filename = sanitizeFilename(file.name || "print-job.pdf");
  const options = parseOptions(form?.get("options") ?? null);
  if (!options) return context.json({ error: "Print options are missing or invalid." }, 400);

  const id = crypto.randomUUID();
  const storageKey = `jobs/${id}`;
  const now = Date.now();
  const mimeType = allowedMimeType(filename, file.type);
  if (!mimeType) return context.json({ error: "The system print queue must send a PDF file." }, 415);
  await context.env.PRINT_FILES.put(storageKey, file.stream(), {
    httpMetadata: { contentType: mimeType },
    customMetadata: { jobId: id, userId: context.get("user").id },
  });
  try {
  await context.env.DB.prepare(
      `INSERT INTO print_jobs (id, user_id, original_filename, mime_type, file_size, storage_key, options_json, status, file_expires_at, created_at, updated_at)
       VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, 'queued', ?8, ?9, ?9)`,
  ).bind(id, context.get("user").id, filename, mimeType, file.size, storageKey, JSON.stringify(options), now + 30 * 86_400_000, now).run();
  } catch (error) {
    await context.env.PRINT_FILES.delete(storageKey);
    throw error;
  }
  await addJobEvent(context.env.DB, id, "queued", null, now);
  return context.json({ id, filename, status: "queued", createdAt: now }, 202);
});

app.get("/api/print/jobs", requireUser, async (context) => {
  const result = await context.env.DB.prepare(
    `SELECT id, original_filename AS filename, mime_type AS mimeType, file_size AS fileSize, status, error_message AS errorMessage,
       options_json AS optionsJson, (storage_key IS NOT NULL AND file_expires_at > ?2) AS canReprint,
       created_at AS createdAt, completed_at AS completedAt
     FROM print_jobs WHERE user_id = ?1 ORDER BY created_at DESC LIMIT 50`,
  ).bind(context.get("user").id, Date.now()).all();
  return context.json({ jobs: result.results.map((job) => ({ ...job, canReprint: Boolean(job.canReprint) })) });
});

app.post("/api/print/jobs/:id/reprint", requireUser, async (context) => {
  const source = await context.env.DB.prepare(
    `SELECT id, original_filename, mime_type, file_size, storage_key, options_json
     FROM print_jobs WHERE id = ?1 AND user_id = ?2 AND file_expires_at > ?3`,
  ).bind(context.req.param("id"), context.get("user").id, Date.now()).first<{
    id: string; original_filename: string; mime_type: string; file_size: number; storage_key: string | null; options_json: string;
  }>();
  if (!source?.storage_key) return context.json({ error: "This print file has expired and can no longer be reprinted." }, 410);
  const object = await context.env.PRINT_FILES.get(source.storage_key);
  if (!object) return context.json({ error: "This print file is no longer available." }, 410);

  const body = await context.req.json<{ options?: unknown }>().catch(() => null);
  const options = body?.options === undefined ? JSON.parse(source.options_json) as PrintOptions : parseOptions(body.options);
  if (!options) return context.json({ error: "Print settings are invalid." }, 400);
  const id = crypto.randomUUID();
  const storageKey = `jobs/${id}`;
  const now = Date.now();
  await context.env.PRINT_FILES.put(storageKey, object.body, {
    httpMetadata: { contentType: source.mime_type },
    customMetadata: { jobId: id, userId: context.get("user").id },
  });
  try {
    await context.env.DB.prepare(
      `INSERT INTO print_jobs (id, user_id, original_filename, mime_type, file_size, storage_key, options_json, status, file_expires_at, created_at, updated_at)
       VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, 'queued', ?8, ?9, ?9)`,
    ).bind(id, context.get("user").id, source.original_filename, source.mime_type, source.file_size, storageKey, JSON.stringify(options), now + 30 * 86_400_000, now).run();
  } catch (error) {
    await context.env.PRINT_FILES.delete(storageKey);
    throw error;
  }
  await addJobEvent(context.env.DB, id, "queued", `Reprint of ${source.id}`, now);
  return context.json({ id, filename: source.original_filename, status: "queued", createdAt: now }, 202);
});

app.post("/api/print/agent/heartbeat", requireAgent, async (context) => {
  const now = Date.now();
  await context.env.DB.prepare(
    `INSERT INTO print_agent_status (id, last_seen_at) VALUES ('office-printer', ?1)
     ON CONFLICT(id) DO UPDATE SET last_seen_at=excluded.last_seen_at`,
  ).bind(now).run();
  return context.json({ ok: true, lastSeenAt: now });
});

app.get("/api/print/agent/jobs/next", requireAgent, async (context) => {
  const now = Date.now();
  const result = await context.env.DB.prepare(
    `UPDATE print_jobs SET status = 'printing', claimed_at = ?1, updated_at = ?1
     WHERE id = (SELECT id FROM print_jobs WHERE status = 'queued' ORDER BY created_at LIMIT 1)
       AND status = 'queued'
     RETURNING id, original_filename AS originalFilename, mime_type AS mimeType, options_json AS optionsJson`,
  ).bind(now).first<{ id: string; originalFilename: string; mimeType: string; optionsJson: string }>();
  if (!result) return context.body(null, 204);
  const row = await context.env.DB.prepare("SELECT user_id FROM print_jobs WHERE id = ?1").bind(result.id).first<{ user_id: string }>();
  await addJobEvent(context.env.DB, result.id, "printing", null, now);
  return context.json({ id: result.id, originalFilename: result.originalFilename, mimeType: result.mimeType, options: JSON.parse(result.optionsJson), userId: row?.user_id ?? "" });
});

app.get("/api/print/agent/jobs/:id/file", requireAgent, async (context) => {
  const job = await context.env.DB.prepare("SELECT storage_key, original_filename, mime_type FROM print_jobs WHERE id = ?1").bind(context.req.param("id")).first<{ storage_key: string | null; original_filename: string; mime_type: string }>();
  if (!job?.storage_key) return context.json({ error: "Print file is no longer available." }, 404);
  const object = await context.env.PRINT_FILES.get(job.storage_key);
  if (!object) return context.json({ error: "Print file is no longer available." }, 404);
  return new Response(object.body, {
    headers: {
      "Content-Type": job.mime_type,
      "Content-Disposition": `attachment; filename*=UTF-8''${encodeURIComponent(job.original_filename)}`,
      "Cache-Control": "private, no-store",
    },
  });
});

app.post("/api/print/agent/jobs/:id/status", requireAgent, async (context) => {
  const id = context.req.param("id");
  const body = await context.req.json<{ status?: unknown; errorMessage?: unknown }>().catch(() => null);
  if (!body || (body.status !== "submitted" && body.status !== "failed") || (body.errorMessage !== undefined && typeof body.errorMessage !== "string")) {
    return context.json({ error: "Invalid job status." }, 400);
  }
  const now = Date.now();
  const update = await context.env.DB.prepare(
    `UPDATE print_jobs SET status = ?1, error_message = ?2, completed_at = ?3, updated_at = ?3
     WHERE id = ?4 AND status = 'printing'`,
  ).bind(body.status, typeof body.errorMessage === "string" ? body.errorMessage.slice(0, 500) : null, now, id).run();
  if (!update.meta.changes) return context.json({ error: "Job not found or no longer in progress." }, 404);
  await addJobEvent(context.env.DB, id, body.status, typeof body.errorMessage === "string" ? body.errorMessage.slice(0, 500) : null, now);
  return context.json({ ok: true });
});

app.get("/api/integration/v1/print-jobs", async (context) => {
  if (!(await hasBearer(context.env.PRINT_AGENCY_API_TOKEN, context.req.header("authorization")))) return context.json({ error: "Unauthorized." }, 401);
  const limit = Math.min(100, Math.max(1, Number(context.req.query("limit") ?? "50") || 50));
  const result = await context.env.DB.prepare(
    `SELECT j.id, j.original_filename AS originalFilename, j.status, j.error_message AS errorMessage,
       j.created_at AS createdAt, j.completed_at AS completedAt, u.name AS userName, u.email AS userEmail
     FROM print_jobs j JOIN user u ON u.id = j.user_id ORDER BY j.created_at DESC LIMIT ?1`,
  ).bind(limit).all();
  const agent = await context.env.DB.prepare("SELECT last_seen_at AS lastSeenAt FROM print_agent_status WHERE id = 'office-printer'").first<{ lastSeenAt: number }>();
  const lastSeenAt = agent?.lastSeenAt ?? null;
  return context.json({ jobs: result.results, printer: { online: lastSeenAt !== null && Date.now() - lastSeenAt < 90_000, lastSeenAt } });
});

export default {
  fetch: app.fetch,
  async scheduled(_controller: ScheduledController, env: Bindings) {
    const now = Date.now();
    const expired = await env.DB.prepare("SELECT id, storage_key FROM print_jobs WHERE file_expires_at < ?1 AND storage_key IS NOT NULL LIMIT 1000").bind(now).all<{ id: string; storage_key: string }>();
    await Promise.all(expired.results.map((row) => env.PRINT_FILES.delete(row.storage_key)));
    if (expired.results.length) {
      const placeholders = expired.results.map((_, index) => `?${index + 1}`).join(",");
      await env.DB.prepare(`UPDATE print_jobs SET storage_key = NULL WHERE id IN (${placeholders})`).bind(...expired.results.map((row) => row.id)).run();
    }
    await env.DB.prepare("DELETE FROM print_sessions WHERE expires_at < ?1").bind(now).run();
    await env.DB.prepare("DELETE FROM print_jobs WHERE created_at < ?1").bind(now - 90 * 86_400_000).run();
  },
};

async function hasBearer(expected: string, authorization: string | undefined) {
  const provided = authorization?.match(/^Bearer\s+(.+)$/i)?.[1]?.trim();
  if (!expected || !provided) return false;
  return constantTimeEqual(await sha256Hex(expected), await sha256Hex(provided));
}

async function constantTimeEqual(left: string, right: string) {
  const encoder = new TextEncoder();
  const [a, b] = await Promise.all([crypto.subtle.digest("SHA-256", encoder.encode(left)), crypto.subtle.digest("SHA-256", encoder.encode(right))]);
  const aa = new Uint8Array(a); const bb = new Uint8Array(b);
  let difference = 0;
  for (let index = 0; index < aa.length; index += 1) difference |= aa[index] ^ bb[index];
  return difference === 0;
}

async function hashPassword(password: string, salt: Uint8Array) {
  const key = await crypto.subtle.importKey("raw", new TextEncoder().encode(password), "PBKDF2", false, ["deriveBits"]);
  const saltBuffer = new Uint8Array(salt).buffer as ArrayBuffer;
  return new Uint8Array(await crypto.subtle.deriveBits({ name: "PBKDF2", hash: "SHA-256", salt: saltBuffer, iterations: PASSWORD_ITERATIONS }, key, 256));
}

async function verifyPassword(password: string, saltText: string, hashText: string) {
  const actual = await hashPassword(password, fromBase64(saltText));
  return constantTimeEqual(toBase64(actual), hashText);
}

async function sha256Hex(value: string) {
  return [...new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(value)))].map((byte) => byte.toString(16).padStart(2, "0")).join("");
}

function toBase64(bytes: Uint8Array) { return btoa(String.fromCharCode(...bytes)); }
function toBase64Url(bytes: Uint8Array) { return toBase64(bytes).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, ""); }
function fromBase64(value: string) { return Uint8Array.from(atob(value), (char) => char.charCodeAt(0)); }
function sanitizeFilename(value: string) { return value.replace(/[\\/:*?"<>|\u0000-\u001f]/g, "_").slice(0, 255) || "print-job.pdf"; }
function allowedMimeType(filename: string, contentType: string) {
  const extension = filename.toLowerCase().split(".").pop();
  const types: Record<string, string> = { pdf: "application/pdf" };
  if (!extension || !types[extension]) return null;
  return types[extension] ?? contentType;
}
function parseOptions(value: unknown): PrintOptions | null {
  try {
    const item = (typeof value === "string" ? JSON.parse(value) : value) as Partial<PrintOptions> | null;
    if (!item || typeof item !== "object") return null;
    if (!Number.isInteger(item.copies) || (item.copies ?? 0) < 1 || (item.copies ?? 51) > 50) return null;
    if (item.color !== "color" && item.color !== "grayscale") return null;
    if (item.duplex !== "simplex" && item.duplex !== "long-edge" && item.duplex !== "short-edge") return null;
    if (item.orientation !== "portrait" && item.orientation !== "landscape") return null;
    if (typeof item.paperSize !== "string" || typeof item.inputTray !== "string" || typeof item.pageRange !== "string" || typeof item.collate !== "boolean") return null;
    return { copies: item.copies!, color: item.color, duplex: item.duplex, paperSize: item.paperSize.slice(0, 40), inputTray: item.inputTray.slice(0, 40), orientation: item.orientation, pageRange: item.pageRange.slice(0, 100), collate: item.collate };
  } catch { return null; }
}
async function addJobEvent(db: D1Database, jobId: string, status: string, message: string | null, createdAt: number) {
  await db.prepare("INSERT INTO print_job_events (id, job_id, status, message, created_at) VALUES (?1, ?2, ?3, ?4, ?5)").bind(crypto.randomUUID(), jobId, status, message, createdAt).run();
}
