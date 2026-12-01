import { Hono } from "hono";
import { createAuth } from "./auth";
import { extensionMimeTypes, HISTORY_DAYS, HISTORY_LIMIT, MAX_FILE_BYTES, printOptionsSchema } from "./print-types";
import type { AppEnv, Bindings } from "./types";

const AGENT_ID = "office-printer";
const ONLINE_WINDOW_MS = 90_000;
const FAILED_FILE_RETENTION_MS = 24 * 60 * 60 * 1000;
const app = new Hono<AppEnv>();

app.on(["GET", "POST", "PUT", "PATCH", "DELETE"], "/api/auth/*", (context) =>
  createAuth(context.env).handler(context.req.raw),
);

app.get("/healthz", (context) => context.json({ ok: true, service: "elevate-print-server" }));

app.get("/api/me", async (context) => {
  const session = await createAuth(context.env).api.getSession({ headers: context.req.raw.headers });
  if (!session) return context.json({ user: null });
  return context.json({ user: { id: session.user.id, name: session.user.name, email: session.user.email } });
});

app.get("/api/printer/status", async (context) => {
  const viewer = await requireViewer(context.env, context.req.raw);
  if (!viewer) return context.json({ error: "Sign in to view printer status." }, 401);
  const row = await context.env.DB.prepare(
    `SELECT last_seen_at AS lastSeenAt FROM print_agent_status WHERE id=?1`,
  ).bind(AGENT_ID).first<{ lastSeenAt: number }>();
  const lastSeenAt = row?.lastSeenAt ?? null;
  return context.json({ online: lastSeenAt !== null && Date.now() - lastSeenAt <= ONLINE_WINDOW_MS, lastSeenAt });
});

app.get("/api/print/jobs", async (context) => {
  const viewer = await requireViewer(context.env, context.req.raw);
  if (!viewer) return context.json({ error: "Sign in to view print history." }, 401);
  const { results = [] } = await context.env.DB.prepare(
    `SELECT id, original_filename AS originalFilename, file_size AS fileSize, status,
            error_message AS errorMessage, options_json AS optionsJson,
            created_at AS createdAt, completed_at AS completedAt
       FROM print_jobs WHERE user_id = ?1 AND created_at >= ?2
       ORDER BY created_at DESC LIMIT ?3`,
  ).bind(viewer.id, Date.now() - HISTORY_DAYS * 86_400_000, HISTORY_LIMIT).all<PrintJobRow>();

  return context.json({ jobs: results.map(publicJob) });
});

app.post("/api/print/jobs", async (context) => {
  const viewer = await requireViewer(context.env, context.req.raw);
  if (!viewer) return context.json({ error: "Sign in to submit a print job." }, 401);

  const filenameHeader = context.req.header("x-print-filename");
  const sizeHeader = context.req.header("x-print-size");
  const rawOptions = context.req.header("x-print-options") ?? "{}";
  if (!filenameHeader || !sizeHeader || !/^\d+$/.test(sizeHeader) || !context.req.raw.body) {
    return context.json({ error: "Choose a document to print." }, 400);
  }

  let filename: string;
  let rawSettings: unknown;
  try {
    filename = decodeURIComponent(filenameHeader);
    rawSettings = JSON.parse(rawOptions);
  } catch {
    return context.json({ error: "The filename or print settings are invalid." }, 400);
  }
  const size = Number(sizeHeader);
  if (!Number.isSafeInteger(size) || size <= 0) return context.json({ error: "Choose a non-empty file." }, 400);
  if (size > MAX_FILE_BYTES) return context.json({ error: "Files must be 50 MB or smaller." }, 413);
  const parsedOptions = printOptionsSchema.safeParse(rawSettings);
  if (!parsedOptions.success) return context.json({ error: "The print settings are invalid." }, 400);

  filename = cleanFilename(filename);
  const extension = filename.split(".").pop()?.toLowerCase() ?? "";
  const mimeType = extensionMimeTypes[extension];
  if (!mimeType) return context.json({ error: "Use a PDF, DOCX, XLSX, PPTX, JPG, or PNG file." }, 415);

  const id = crypto.randomUUID();
  const storageKey = `print-jobs/${id}/${filename}`;
  const now = Date.now();
  try {
    await context.env.PRINT_FILES.put(storageKey, limitUpload(context.req.raw.body, size), {
      httpMetadata: { contentType: mimeType, cacheControl: "private, no-store" },
    });
    await context.env.DB.prepare(
      `INSERT INTO print_jobs (id, user_id, original_filename, mime_type, file_size, storage_key,
       options_json, status, created_at, updated_at)
       VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, 'queued', ?8, ?8)`,
    ).bind(id, viewer.id, filename, mimeType, size, storageKey, JSON.stringify(parsedOptions.data), now).run();
  } catch (error) {
    await context.env.PRINT_FILES.delete(storageKey).catch(() => undefined);
    console.error("Print job upload failed", error);
    return context.json({ error: "The document could not be queued. Please try again." }, 500);
  }

  return context.json({ job: { id, originalFilename: filename, status: "queued", createdAt: now } }, 201);
});

app.get("/api/print/agent/jobs/next", async (context) => {
  if (!(await hasBearer(context.env.PRINT_AGENT_TOKEN, context.req.header("authorization")))) {
    return context.json({ error: "Unauthorized print agent." }, 401);
  }
  const now = Date.now();
  const staleAt = now - 15 * 60_000;
  await context.env.DB.prepare(
    `UPDATE print_jobs SET status='failed',
       error_message='Agent stopped after claiming this job. Check the printer before retrying.',
       file_expires_at=?1, updated_at=?2
     WHERE status='printing' AND claimed_at < ?3`,
  ).bind(now + FAILED_FILE_RETENTION_MS, now, staleAt).run();

  const next = await context.env.DB.prepare(
    `SELECT id, original_filename AS originalFilename, mime_type AS mimeType, options_json AS optionsJson
       FROM print_jobs WHERE status='queued' ORDER BY created_at ASC LIMIT 1`,
  ).first<Pick<PrintJobRow, "id" | "originalFilename" | "mimeType" | "optionsJson">>();
  if (!next) return new Response(null, { status: 204 });

  const claimed = await context.env.DB.prepare(
    `UPDATE print_jobs SET status='printing', claimed_at=?1, updated_at=?1
       WHERE id=?2 AND status='queued' RETURNING id`,
  ).bind(now, next.id).first<{ id: string }>();
  if (!claimed) return new Response(null, { status: 204 });

  return context.json({
    id: next.id,
    originalFilename: next.originalFilename,
    mimeType: next.mimeType,
    options: parseOptions(next.optionsJson),
  });
});

app.post("/api/print/agent/heartbeat", async (context) => {
  if (!(await hasBearer(context.env.PRINT_AGENT_TOKEN, context.req.header("authorization")))) {
    return context.json({ error: "Unauthorized print agent." }, 401);
  }
  await context.env.DB.prepare(
    `INSERT INTO print_agent_status (id, last_seen_at) VALUES (?1, ?2)
     ON CONFLICT(id) DO UPDATE SET last_seen_at=excluded.last_seen_at`,
  ).bind(AGENT_ID, Date.now()).run();
  return context.json({ ok: true });
});

app.get("/api/print/agent/jobs/:jobId/file", async (context) => {
  if (!(await hasBearer(context.env.PRINT_AGENT_TOKEN, context.req.header("authorization")))) {
    return context.json({ error: "Unauthorized print agent." }, 401);
  }
  const job = await context.env.DB.prepare(
    `SELECT storage_key AS storageKey, status FROM print_jobs WHERE id=?1 LIMIT 1`,
  ).bind(context.req.param("jobId")).first<{ storageKey: string | null; status: string }>();
  if (!job || job.status !== "printing" || !job.storageKey) return context.json({ error: "Print file not found." }, 404);
  const object = await context.env.PRINT_FILES.get(job.storageKey);
  if (!object) return context.json({ error: "Print file has expired." }, 404);
  const filename = job.storageKey.split("/").pop() ?? "print-file";
  return new Response(object.body, {
    headers: {
      "Content-Type": object.httpMetadata?.contentType ?? "application/octet-stream",
      "Content-Length": String(object.size),
      "Content-Disposition": `attachment; filename="${filename}"`,
      "Cache-Control": "private, no-store",
      "X-Content-Type-Options": "nosniff",
    },
  });
});

app.post("/api/print/agent/jobs/:jobId/status", async (context) => {
  if (!(await hasBearer(context.env.PRINT_AGENT_TOKEN, context.req.header("authorization")))) {
    return context.json({ error: "Unauthorized print agent." }, 401);
  }
  const body = await context.req.json<{ status?: string; errorMessage?: string }>().catch(() => null);
  if (!body || (body.status !== "submitted" && body.status !== "failed")) {
    return context.json({ error: "Job status must be submitted or failed." }, 400);
  }
  const id = context.req.param("jobId");
  const job = await context.env.DB.prepare(
    `SELECT storage_key AS storageKey, status FROM print_jobs WHERE id=?1 LIMIT 1`,
  ).bind(id).first<{ storageKey: string | null; status: string }>();
  if (!job || job.status !== "printing") return context.json({ error: "This job is no longer being processed." }, 409);

  const now = Date.now();
  if (body.status === "submitted" && job.storageKey) await context.env.PRINT_FILES.delete(job.storageKey).catch(() => undefined);
  await context.env.DB.prepare(
    `UPDATE print_jobs SET status=?1, error_message=?2, storage_key=?3, file_expires_at=?4,
       completed_at=?5, updated_at=?6 WHERE id=?7 AND status='printing'`,
  ).bind(
    body.status,
    body.status === "failed" ? String(body.errorMessage ?? "Printing failed.").slice(0, 1000) : null,
    body.status === "submitted" ? null : job.storageKey,
    body.status === "failed" ? now + FAILED_FILE_RETENTION_MS : null,
    body.status === "submitted" ? now : null,
    now,
    id,
  ).run();
  return context.json({ ok: true });
});

app.get("/", (context) => context.json({ service: "elevate-print-server", userInterface: false }));

export default {
  fetch: app.fetch,
  async scheduled(_controller: ScheduledController, env: Bindings) {
    await cleanExpired(env);
  },
};

type PrintJobRow = {
  id: string;
  originalFilename: string;
  fileSize: number;
  status: string;
  errorMessage: string | null;
  optionsJson: string;
  createdAt: number;
  completedAt: number | null;
  mimeType?: string;
};

async function requireViewer(env: Bindings, request: Request) {
  const session = await createAuth(env).api.getSession({ headers: request.headers });
  if (!session) return null;
  return { id: session.user.id, email: session.user.email, name: session.user.name };
}

function publicJob(row: PrintJobRow) {
  let options: unknown = {};
  try { options = JSON.parse(row.optionsJson); } catch { /* hide invalid stored settings */ }
  return { ...row, options, optionsJson: undefined };
}

function parseOptions(serialized: string) {
  try {
    const parsed = printOptionsSchema.safeParse(JSON.parse(serialized));
    if (parsed.success) return parsed.data;
  } catch { /* use defaults below */ }
  return printOptionsSchema.parse({});
}

function cleanFilename(input: string) {
  const filename = input.normalize("NFKC").split(/[\\/]/).pop() ?? "";
  return filename.replace(/[^a-zA-Z0-9._ -]/g, "-").replace(/\s+/g, " ").slice(0, 180) || "print-job.pdf";
}

function limitUpload(body: ReadableStream<Uint8Array>, expectedSize: number) {
  let size = 0;
  const reader = body.getReader();
  return new ReadableStream<Uint8Array>({
    async pull(controller) {
      try {
        const { done, value } = await reader.read();
        if (done) {
          if (size !== expectedSize) return controller.error(new Error("Uploaded file size did not match."));
          return controller.close();
        }
        size += value.byteLength;
        if (size > MAX_FILE_BYTES || size > expectedSize) {
          await reader.cancel();
          return controller.error(new Error("Uploaded file exceeds the allowed size."));
        }
        controller.enqueue(value);
      } catch (error) {
        controller.error(error);
      }
    },
    cancel(reason) { return reader.cancel(reason); },
  });
}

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

async function cleanExpired(env: Bindings) {
  const now = Date.now();
  const expiredFiles = await env.DB.prepare(
    `SELECT id, storage_key AS storageKey FROM print_jobs WHERE storage_key IS NOT NULL AND file_expires_at <= ?1`,
  ).bind(now).all<{ id: string; storageKey: string }>();
  for (const job of expiredFiles.results ?? []) {
    await env.PRINT_FILES.delete(job.storageKey).catch(() => undefined);
    await env.DB.prepare(`UPDATE print_jobs SET storage_key=NULL, file_expires_at=NULL, updated_at=?1 WHERE id=?2`)
      .bind(now, job.id).run();
  }

  const oldJobs = await env.DB.prepare(
    `SELECT id, storage_key AS storageKey FROM print_jobs WHERE created_at < ?1`,
  ).bind(now - HISTORY_DAYS * 86_400_000).all<{ id: string; storageKey: string | null }>();
  for (const job of oldJobs.results ?? []) if (job.storageKey) await env.PRINT_FILES.delete(job.storageKey).catch(() => undefined);
  if (oldJobs.results?.length) {
    const placeholders = oldJobs.results.map(() => "?").join(",");
    await env.DB.prepare(`DELETE FROM print_jobs WHERE id IN (${placeholders})`).bind(...oldJobs.results.map((job) => job.id)).run();
  }
}

