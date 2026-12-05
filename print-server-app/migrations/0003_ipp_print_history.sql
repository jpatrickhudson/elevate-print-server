CREATE TABLE IF NOT EXISTS ipp_print_history (
  event_id TEXT PRIMARY KEY NOT NULL,
  cups_job_id INTEGER NOT NULL,
  printer_name TEXT NOT NULL,
  user_name TEXT NOT NULL,
  document_name TEXT NOT NULL,
  client_host TEXT,
  pages INTEGER NOT NULL DEFAULT 0,
  status TEXT NOT NULL CHECK (status IN ('completed', 'failed')),
  error_message TEXT,
  completed_at INTEGER NOT NULL,
  created_at INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS ipp_print_history_completed_idx ON ipp_print_history(completed_at DESC);
