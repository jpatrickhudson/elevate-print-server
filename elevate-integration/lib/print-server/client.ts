export type PrintServerDashboardData = {
  jobs: Array<{
    id: string;
    originalFilename: string;
    status: "queued" | "printing" | "submitted" | "failed";
    errorMessage: string | null;
    createdAt: number;
    completedAt: number | null;
    userName: string | null;
    userEmail: string | null;
  }>;
  printer: { online: boolean; lastSeenAt: number | null };
};

export async function getPrintServerDashboard(limit = 25): Promise<PrintServerDashboardData> {
  const baseUrl = process.env.PRINT_SERVER_API_URL?.trim().replace(/\/$/, "");
  const token = process.env.PRINT_SERVER_API_TOKEN?.trim();
  if (!baseUrl || !token) throw new Error("Print Server dashboard integration is not configured.");

  const target = new URL("/api/integration/v1/print-jobs", baseUrl);
  target.searchParams.set("limit", String(Math.min(Math.max(Math.floor(limit), 1), 100)));
  const response = await fetch(target, {
    headers: { Authorization: `Bearer ${token}`, Accept: "application/json" },
    cache: "no-store",
    signal: AbortSignal.timeout(8_000),
  });
  if (!response.ok) throw new Error(`Print Server returned ${response.status}.`);
  return response.json() as Promise<PrintServerDashboardData>;
}
