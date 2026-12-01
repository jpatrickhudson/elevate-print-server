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

app.get("/api/integration/v1/print-jobs", async (context) => {
  if (!(await hasBearer(context.env.PRINT_AGENCY_API_TOKEN, context.req.header("authorization")))) {
    return context.json({ error: "Unauthorized." }, 401);
  }
  const requestedLimit = Number(context.req.query("limit") ?? 25);
  const limit = Number.isFinite(requestedLimit) ? Math.min(Math.max(Math.floor(requestedLimit), 1), 100) : 25;
  const since = Number(context.req.query("since") ?? 0);
  const { results = [] } = await context.env.DB.prepare(
    `SELECT j.id, j.original_filename AS originalFilename, j.status, j.error_message AS errorMessage,
            j.created_at AS createdAt, j.completed_at AS completedAt,
            u.name AS userName, u.email AS userEmail
       FROM print_jobs j JOIN user u ON u.id=j.user_id
       WHERE j.created_at >= ?1 ORDER BY j.created_at DESC LIMIT ?2`,
  ).bind(Number.isFinite(since) && since > 0 ? since : Date.now() - HISTORY_DAYS * 86_400_000, limit).all();

  const agent = await context.env.DB.prepare(
    `SELECT last_seen_at AS lastSeenAt FROM print_agent_status WHERE id=?1`,
  ).bind(AGENT_ID).first<{ lastSeenAt: number }>();
  const lastSeenAt = agent?.lastSeenAt ?? null;
  return context.json({
    jobs: results,
    printer: { online: lastSeenAt !== null && Date.now() - lastSeenAt <= ONLINE_WINDOW_MS, lastSeenAt },
  });
});

app.get("/", (context) => context.html(homePage));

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

const homePage = `<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Elevate Print</title>
<style>
:root{font-family:Inter,ui-sans-serif,system-ui,-apple-system,"Segoe UI",sans-serif;color:#182230;background:#f5f7fa}*{box-sizing:border-box}body{margin:0}header{background:#17263b;color:#fff;padding:18px max(24px,calc((100vw - 1040px)/2));display:flex;align-items:center;justify-content:space-between}header strong{font-size:18px}main{max-width:1040px;margin:36px auto;padding:0 20px}.card{background:#fff;border:1px solid #e2e7ee;border-radius:14px;padding:22px;margin:18px 0;box-shadow:0 4px 18px #1734560b}h1{font-size:28px;margin:0 0 6px}h2{font-size:18px;margin:0 0 16px}.muted{color:#627083}.row{display:flex;gap:12px;align-items:center;flex-wrap:wrap}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(190px,1fr));gap:14px}label{display:grid;gap:6px;font-size:13px;font-weight:600}input,select{font:inherit;padding:9px 10px;border:1px solid #cbd4df;border-radius:8px;background:white}button{border:0;border-radius:8px;padding:10px 15px;background:#156dce;color:white;font:inherit;font-weight:650;cursor:pointer}button.secondary{background:#eaf0f6;color:#26374b}button:disabled{opacity:.55;cursor:wait}.pill{padding:4px 9px;border-radius:999px;background:#edf2f7;font-size:12px}.online{color:#087443;background:#e5f6ed}.offline{color:#9a5813;background:#fff2dc}table{width:100%;border-collapse:collapse}th,td{text-align:left;padding:11px 8px;border-bottom:1px solid #edf0f4;font-size:13px}th{color:#607084;font-weight:600}.error{color:#af2537}.success{color:#087443}@media(max-width:600px){main{margin:20px auto}.card{padding:17px;overflow:auto}header{padding:16px 20px}}
</style></head><body><header><strong>Elevate Print</strong><div class="row"><span id="agent" class="pill">Printer status loading</span><button id="logout" class="secondary" hidden>Sign out</button></div></header>
<main><section id="signed-out" class="card" hidden><h1 id="auth-title">Sign in to Print Server</h1><p class="muted">Use your Print Server email and password.</p><form id="auth-form"><label id="name-label" hidden>Name<input id="name" autocomplete="name" maxlength="120"></label><div class="grid"><label>Email<input id="email" type="email" autocomplete="username" required maxlength="320"></label><label>Password<input id="password" type="password" autocomplete="current-password" required minlength="10" maxlength="128"></label></div><p id="signin-message" class="muted" role="status"></p><div class="row"><button id="auth-submit" type="submit">Sign in</button><button id="auth-toggle" type="button" class="secondary">Create account</button></div></form></section>
<section id="workspace" hidden><div><h1>Print desk</h1><p class="muted">Send a document to the HP Color LaserJet Enterprise 5700.</p></div>
<section class="card"><h2>New print job</h2><form id="job-form"><div class="grid"><label>Document<input id="file" type="file" accept=".pdf,.docx,.xlsx,.pptx,.jpg,.jpeg,.png" required></label><label>Copies<input id="copies" type="number" min="1" max="50" value="1"></label><label>Color<select id="color"><option value="color">Color</option><option value="grayscale">Black and white</option></select></label><label>Paper<select id="paper"><option value="letter">Letter</option><option value="legal">Legal</option><option value="executive">Executive</option><option value="statement">Statement</option><option value="oficio">Oficio</option><option value="4x6">4×6</option><option value="5x7">5×7</option><option value="5x8">5×8</option></select></label><label>Print sides<select id="duplex"><option value="simplex">One side</option><option value="long-edge">Two sided, long edge</option><option value="short-edge">Two sided, short edge</option></select></label><label>Pages<input id="pages" type="text" placeholder="All pages or 1,3-5"></label><label>Orientation<select id="orientation"><option value="auto">Automatic</option><option value="portrait">Portrait</option><option value="landscape">Landscape</option></select></label><label>Paper tray<select id="tray"><option value="auto">Automatic</option><option value="tray1">Tray 1</option><option value="tray2">Tray 2</option></select></label></div><p class="muted">PDF, Word, Excel, PowerPoint, JPG, or PNG. Maximum 50 MB.</p><div class="row"><button id="submit" type="submit">Send to printer</button><span id="message" class="muted" role="status"></span></div></form></section>
<section class="card"><h2>Your recent print jobs</h2><table><thead><tr><th>Document</th><th>Status</th><th>Submitted</th><th>Details</th></tr></thead><tbody id="jobs"></tbody></table><p id="empty" class="muted" hidden>No recent print jobs.</p></section></section></main>
<script>
const q=(s)=>document.querySelector(s), date=(v)=>v?new Date(v).toLocaleString():"—";
async function load(){const me=await fetch('/api/me').then(r=>r.json());q('#signed-out').hidden=!!me.user;q('#workspace').hidden=!me.user;q('#logout').hidden=!me.user;if(!me.user)return;const response=await fetch('/api/print/jobs');const data=await response.json();q('#jobs').replaceChildren(...data.jobs.map(j=>{const tr=document.createElement('tr');for(const value of [j.originalFilename,j.status,date(j.createdAt),j.errorMessage||'']){const td=document.createElement('td');td.textContent=value;tr.append(td)}return tr}));q('#empty').hidden=data.jobs.length>0}
let creatingAccount=false;
q('#auth-toggle').onclick=()=>{creatingAccount=!creatingAccount;q('#auth-title').textContent=creatingAccount?'Create your Print Server account':'Sign in to Print Server';q('#name-label').hidden=!creatingAccount;q('#name').required=creatingAccount;q('#password').autocomplete=creatingAccount?'new-password':'current-password';q('#auth-submit').textContent=creatingAccount?'Create account':'Sign in';q('#auth-toggle').textContent=creatingAccount?'Back to sign in':'Create account';q('#signin-message').textContent=''};
q('#auth-form').onsubmit=async(e)=>{e.preventDefault();const button=q('#auth-submit');button.disabled=true;q('#signin-message').textContent=creatingAccount?'Creating account…':'Signing in…';try{const r=await fetch('/api/auth/'+(creatingAccount?'sign-up/email':'sign-in/email'),{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({name:q('#name').value.trim()||q('#email').value.trim().split('@')[0],email:q('#email').value.trim(),password:q('#password').value,callbackURL:location.origin+'/'})});const d=await r.json();if(!r.ok)throw Error(d.message||'Could not sign in. Check your email and password.');q('#signin-message').textContent='';await load()}catch(error){q('#signin-message').textContent=error.message;q('#signin-message').className='error'}finally{button.disabled=false}};
q('#logout').onclick=async()=>{await fetch('/api/auth/sign-out',{method:'POST',headers:{'content-type':'application/json'},body:'{}'});location.reload()};
q('#job-form').onsubmit=async(e)=>{e.preventDefault();const file=q('#file').files[0];if(!file)return;const button=q('#submit');button.disabled=true;q('#message').textContent='Uploading document…';const options={copies:Number(q('#copies').value),color:q('#color').value,duplex:q('#duplex').value,paperSize:q('#paper').value,inputTray:q('#tray').value,orientation:q('#orientation').value,pageRange:q('#pages').value,collate:true};try{const r=await fetch('/api/print/jobs',{method:'POST',headers:{'content-type':'application/octet-stream','x-print-filename':encodeURIComponent(file.name),'x-print-size':String(file.size),'x-print-options':JSON.stringify(options)},body:file});const d=await r.json();if(!r.ok)throw Error(d.error||'Could not submit this document.');q('#message').textContent='Added to the print queue.';q('#message').className='success';q('#job-form').reset();q('#copies').value='1';await load()}catch(error){q('#message').textContent=error.message;q('#message').className='error'}finally{button.disabled=false}};
async function loadPrinter(){try{const data=await fetch('/api/printer/status').then(r=>r.json());q('#agent').textContent=data.online?'Printer online':'Printer offline';q('#agent').className='pill '+(data.online?'online':'offline')}catch{q('#agent').textContent='Printer status unavailable'}}
load();loadPrinter();
</script></body></html>`;
