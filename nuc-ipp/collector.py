#!/usr/bin/env python3
"""Forward completed CUPS job metadata to the separate Print Server API."""

from __future__ import annotations

import json
import sqlite3
import time
import urllib.error
import urllib.request
from pathlib import Path

import cups

CONFIG_PATH = Path("/etc/elevate-print-history/config.json")
STATE_PATH = Path("/var/lib/elevate-print-history/state.sqlite3")
POLL_SECONDS = 15


def load_config() -> dict[str, str]:
    config = json.loads(CONFIG_PATH.read_text(encoding="utf-8"))
    for key in ("api_url", "agent_token"):
        if not isinstance(config.get(key), str) or not config[key]:
            raise ValueError(f"Missing {key} in {CONFIG_PATH}")
    return config


def open_state() -> sqlite3.Connection:
    STATE_PATH.parent.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(STATE_PATH)
    db.execute("CREATE TABLE IF NOT EXISTS sent_events (event_id TEXT PRIMARY KEY, sent_at INTEGER NOT NULL)")
    return db


def event_from_job(job_id: int, job: dict) -> dict:
    completed = int(job.get("time-at-completed") or job.get("time-at-creation") or time.time())
    event_id = str(job.get("job-uuid") or f"cups:{job_id}:{completed}")
    job_state = int(job.get("job-state") or 9)
    return {
        "eventId": event_id,
        "cupsJobId": int(job_id),
        "printerName": str(job.get("printer-name") or "HP Color LaserJet Enterprise 5700")[:128],
        "userName": str(job.get("job-originating-user-name") or job.get("job-originating-user") or "unknown")[:128],
        "documentName": str(job.get("job-name") or "Untitled print job")[:255],
        "clientHost": str(job.get("job-originating-host-name") or "")[:255],
        "pages": max(0, int(job.get("job-media-sheets-completed") or job.get("job-impressions-completed") or 0)),
        "status": "completed" if job_state == 9 else "failed",
        "completedAt": completed * 1000,
        "errorMessage": str(job.get("job-state-message") or "")[:500] if job_state != 9 else None,
    }


def submit(config: dict[str, str], event: dict) -> None:
    post_json(config, "/api/print/agent/ipp-events", event)


def post_json(config: dict[str, str], path: str, payload_value: dict) -> None:
    payload = json.dumps(payload_value).encode("utf-8")
    request = urllib.request.Request(
        config["api_url"].rstrip("/") + path,
        data=payload,
        headers={
            "Authorization": "Bearer " + config["agent_token"],
            "Content-Type": "application/json",
        },
        method="POST",
    )
    with urllib.request.urlopen(request, timeout=15) as response:
        if response.status < 200 or response.status >= 300:
            raise RuntimeError(f"Print history API returned HTTP {response.status}")


def main() -> None:
    config = load_config()
    state = open_state()
    connection = cups.Connection()
    while True:
        try:
            jobs = connection.getJobs(
                which_jobs="completed",
                my_jobs=False,
                requested_attributes=[
                    "job-uuid", "printer-name", "job-name", "job-originating-user-name",
                    "job-originating-host-name", "job-state", "job-state-message",
                    "time-at-completed", "time-at-creation",
                    "job-media-sheets-completed", "job-impressions-completed",
                ],
            )
            for job_id, job in jobs.items():
                event = event_from_job(job_id, job)
                already_sent = state.execute(
                    "SELECT 1 FROM sent_events WHERE event_id=?", (event["eventId"],)
                ).fetchone()
                if already_sent:
                    continue
                submit(config, event)
                state.execute(
                    "INSERT OR IGNORE INTO sent_events(event_id, sent_at) VALUES (?, ?)",
                    (event["eventId"], int(time.time())),
                )
                state.commit()
            post_json(config, "/api/print/agent/heartbeat", {})
        except Exception as error:
            print(f"Print history sync will retry: {error}", flush=True)
        time.sleep(POLL_SECONDS)


if __name__ == "__main__":
    main()
