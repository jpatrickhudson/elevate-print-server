import { NextResponse } from "next/server";
import { requireViewer } from "@/lib/auth-server";
import { getPrintServerDashboard } from "@/lib/print-server/client";

export const dynamic = "force-dynamic";

export async function GET(request: Request) {
  const viewer = await requireViewer();
  if (viewer.role === "client") return NextResponse.json({ error: "Not found." }, { status: 404 });

  const url = new URL(request.url);
  const requestedLimit = Number(url.searchParams.get("limit") ?? "25");
  const limit = Number.isFinite(requestedLimit) ? Math.min(Math.max(Math.floor(requestedLimit), 1), 100) : 25;
  try {
    const data = await getPrintServerDashboard(limit);
    return NextResponse.json(data, { headers: { "Cache-Control": "private, no-store" } });
  } catch (error) {
    console.error("Print Server dashboard request failed", error);
    return NextResponse.json({ error: "Print activity is temporarily unavailable." }, { status: 502 });
  }
}
