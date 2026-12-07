// app/api/cron/laporan-harian/route.ts
import { NextRequest, NextResponse } from "next/server";
import { getTodayDateOnly } from "@/lib/services/attendance-service";
import { runDailyReport } from "@/lib/services/daily-report-service";

// Vercel Cron (vercel.json): "0 5 * * *" UTC = 12:00 Asia/Jakarta, setiap
// hari. Hari non-sekolah di-skip di dalam runDailyReport().
// Diamankan dengan Authorization: Bearer <CRON_SECRET>. Rerun manual
// (lewati guard "sudah terkirim"): ?force=1 dengan header yang sama.
export const dynamic = "force-dynamic";

export async function GET(req: NextRequest) {
  const secret = process.env.CRON_SECRET;
  const authHeader = req.headers.get("authorization");

  if (!secret || authHeader !== `Bearer ${secret}`) {
    return NextResponse.json({ message: "Unauthorized" }, { status: 401 });
  }

  const force = req.nextUrl.searchParams.get("force") === "1";

  try {
    const result = await runDailyReport({ date: getTodayDateOnly(), force });
    return NextResponse.json(result);
  } catch (err) {
    console.error("Laporan harian cron error:", err);
    return NextResponse.json({ message: "Terjadi kesalahan pada server." }, { status: 500 });
  }
}
