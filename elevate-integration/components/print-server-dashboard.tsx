"use client";

import { useEffect, useState } from "react";
import type { PrintServerDashboardData } from "../lib/print-server/client";

const dateTime = (value: number | null) => value == null
  ? "—"
  : new Intl.DateTimeFormat("en-US", { dateStyle: "medium", timeStyle: "short" }).format(new Date(value));

export function PrintServerDashboard() {
  const [data, setData] = useState<PrintServerDashboardData | null>(null);
  const [unavailable, setUnavailable] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    fetch("/api/integrations/print/recent?limit=8", { cache: "no-store", signal: controller.signal })
      .then(async (response) => {
        if (!response.ok) throw new Error("Print activity is unavailable.");
        return response.json() as Promise<PrintServerDashboardData>;
      })
      .then(setData)
      .catch((error: unknown) => {
        if (!(error instanceof DOMException && error.name === "AbortError")) setUnavailable(true);
      });
    return () => controller.abort();
  }, []);

  return (
    <section className="ui-panel p-4 sm:p-5" aria-label="Print server activity">
      <header className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <p className="font-mono text-[10px] uppercase tracking-[0.06em] text-muted">Office operations</p>
          <h2 className="mt-1 text-[16px] font-medium text-foreground">Print activity</h2>
          <p className="mt-1 text-[11px] text-muted">
            {data ? `HP Color LaserJet Enterprise 5700 · ${data.printer.online ? "NUC online" : "NUC offline"}` : "Recent jobs from the office print server"}
          </p>
        </div>
      </header>
      {unavailable ? <p className="mt-4 rounded-md border border-dashed border-border px-3 py-4 text-[12px] text-muted">Print activity is temporarily unavailable.</p> : null}
      {!data && !unavailable ? <p className="mt-4 text-[12px] text-muted">Loading recent print jobs…</p> : null}
      {data?.jobs.length ? (
        <div className="mt-3 overflow-x-auto">
          <table className="w-full text-left text-[12px]">
            <thead className="text-[10px] uppercase tracking-wide text-muted">
              <tr><th className="py-2 pr-3 font-medium">Document</th><th className="py-2 pr-3 font-medium">Requested by</th><th className="py-2 pr-3 font-medium">Status</th><th className="py-2 text-right font-medium">Submitted</th></tr>
            </thead>
            <tbody>
              {data.jobs.map((job) => <tr key={job.id} className="border-t border-border">
                <td className="max-w-[240px] truncate py-2.5 pr-3 font-medium text-foreground" title={job.originalFilename}>{job.originalFilename}</td>
                <td className="py-2.5 pr-3 text-muted">{job.userName || job.userEmail || "Team member"}</td>
                <td className="py-2.5 pr-3 capitalize text-muted" title={job.errorMessage || undefined}>{job.status}</td>
                <td className="whitespace-nowrap py-2.5 text-right text-muted">{dateTime(job.createdAt)}</td>
              </tr>)}
            </tbody>
          </table>
        </div>
      ) : null}
      {data && !data.jobs.length ? <p className="mt-4 text-[12px] text-muted">No print jobs in the recent history.</p> : null}
    </section>
  );
}
