CREATE TABLE IF NOT EXISTS print_jobs (
  id TEXT PRIMARY KEY NOT NULL,
  user_id TEXT NOT NULL REFERENCES user(id) ON DELETE RESTRICT,
  original_filename TEXT NOT NULL,
  mime_type TEXT NOT NULL,
  file_size INTEGER NOT NULL,
  storage_key TEXT,
  options_json TEXT NOT NULL,
  status TEXT NOT NULL DEFAULT 'queued' CHECK (status IN ('queued', 'printing', 'submitted', 'failed')),
  error_message TEXT,
  claimed_at INTEGER,
  file_expires_at INTEGER,
  completed_at INTEGER,
  created_at INTEGER NOT NULL,
  updated_at INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS print_jobs_status_created_idx ON print_jobs(status, created_at);
CREATE INDEX IF NOT EXISTS print_jobs_created_idx ON print_jobs(created_at);
CREATE INDEX IF NOT EXISTS print_jobs_user_created_idx ON print_jobs(user_id, created_at);

CREATE TABLE IF NOT EXISTS print_agent_status (
  id TEXT PRIMARY KEY NOT NULL CHECK (id = 'office-printer'),
  last_seen_at INTEGER NOT NULL DEFAULT 0
);

INSERT OR IGNORE INTO print_agent_status (id, last_seen_at) VALUES ('office-printer', 0);
