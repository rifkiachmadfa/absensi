// app/api/cron/blast-belum-absen/route.ts
import { NextRequest, NextResponse } from "next/server";
import { getTodayDateOnly } from "@/lib/services/attendance-service";
import { runAbsenceBlast } from "@/lib/services/absence-blast-service";

// Dipanggil oleh Vercel Cron (vercel.json): "0 0 * * *" UTC = 07:00
// Asia/Jakarta, setiap hari. Hari non-sekolah (akhir pekan/libur) di-skip di
// dalam runAbsenceBlast() lewat isNonSchoolDay(), sama seperti auto-ALPHA.
//
// Mengirim 1 pesan per kelas secara sekuensial dengan jeda 2-4 detik, jadi
// total bisa puluhan detik untuk belasan kelas -- maxDuration dinaikkan
// supaya fungsi tidak dipotong di tengah blast.
export const maxDuration = 120;
export const dynamic = "force-dynamic";

// Diamankan sama seperti /api/cron/auto-alpha: Authorization: Bearer
// <CRON_SECRET>. Tanpa CRON_SECRET yang cocok (atau env belum diset), ditolak.
//
// Rerun manual setelah blast gagal di tengah jalan (guard "sudah terkirim
// hari ini" dilewati): GET /api/cron/blast-belum-absen?force=1 dengan header
// Authorization yang sama.
export async function GET(req: NextRequest) {
  const secret = process.env.CRON_SECRET;
  const authHeader = req.headers.get("authorization");

  if (!secret || authHeader !== `Bearer ${secret}`) {
    return NextResponse.json({ message: "Unauthorized" }, { status: 401 });
  }

  const force = req.nextUrl.searchParams.get("force") === "1";

  try {
    const result = await runAbsenceBlast({ date: getTodayDateOnly(), force });
    return NextResponse.json(result);
  } catch (err) {
    console.error("Blast belum absen cron error:", err);
    return NextResponse.json({ message: "Terjadi kesalahan pada server." }, { status: 500 });
  }
}
