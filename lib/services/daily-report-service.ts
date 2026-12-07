// lib/services/daily-report-service.ts
import "server-only";
import { prisma } from "@/lib/prisma";
import { AuditAction } from "@/app/generated/prisma/client";
import {
  AttendanceService,
  isNonSchoolDay,
  type AbsenteeClass,
} from "@/lib/services/attendance-service";
import { AUTO_MESSAGE_NOTE, sendGroupMessage } from "@/lib/services/whatsapp-service";


// Laporan harian "siswa tidak hadir" ke SATU grup WhatsApp (1 pesan berisi
// semua kelas). Dipanggil HANYA oleh cron (app/api/cron/laporan-harian).
// Menggantikan cron auto-ALPHA: siswa yang tidak scan TIDAK diubah otomatis
// jadi ALPHA, hanya dilaporkan apa adanya.

const AUDIT_ENTITY = "DailyAbsenceReport";
const GROUP_ID_PATTERN = /^\d+(-\d+)?@g\.us$/;

export type DailyReportResult =
  | { ok: true; skipped: "NON_SCHOOL_DAY" | "GROUP_NOT_CONFIGURED" | "ALREADY_SENT" }
  | { ok: true; skipped: null; sent: boolean; reason?: string };

// Kode alasan singkat: (i) izin, (s) sakit, (d) dispensasi, (a) alpha,
// (b) belum ada keterangan / belum absen.
const REASON_CODE: Record<string, string> = {
  IZIN: "i",
  SAKIT: "s",
  DISPENSASI: "d",
  ALPHA: "a",
  BELUM_ABSEN: "b",
};

function formatDateLabel(date: Date): string {
  return new Intl.DateTimeFormat("id-ID", {
    timeZone: "UTC", // date-only midnight UTC = tanggal kalender Jakarta
    weekday: "long",
    day: "numeric",
    month: "long",
    year: "numeric",
  }).format(date);
}

export function buildDailyReportMessage(dateLabel: string, classes: AbsenteeClass[]): string {
  const blocks = classes.map((kelas) => {
    const body =
      kelas.absentees.length === 0
        ? ["Hadir Semua"]
        : kelas.absentees.map(
            (s, i) => `${i + 1}. ${s.name} (${REASON_CODE[s.status] ?? "?"})`
          );
    return [`*${kelas.className}*`, "", ...body].join("\n");
  });

  return [
    "*Laporan Absensi Harian*",
    dateLabel,
    "",
    blocks.join("\n\n\n"),
    "",
    "Ket: i=izin, s=sakit, d=dispensasi, a=alpha, b=belum ada keterangan",
    "",
    AUTO_MESSAGE_NOTE,
  ].join("\n");
}

async function writeAudit(entityId: string, description: string) {
  try {
    await prisma.auditLog.create({
      data: { userId: null, action: AuditAction.CREATE, entity: AUDIT_ENTITY, entityId, description },
    });
  } catch (error) {
    console.error("[DailyReport] Gagal menulis audit log:", error);
  }
}

export async function runDailyReport(params: {
  date: Date;
  force?: boolean;
}): Promise<DailyReportResult> {
  const { date, force = false } = params;
  const dateKey = date.toISOString().slice(0, 10);

  if (await isNonSchoolDay(date)) return { ok: true, skipped: "NON_SCHOOL_DAY" };

  const groupId = (process.env.FONNTE_REPORT_GROUP_ID ?? process.env.FONNTE_ABSENCE_GROUP_ID)?.trim();
  if (!groupId || !GROUP_ID_PATTERN.test(groupId)) {
    console.warn("[DailyReport] Skip: FONNTE_ABSENCE_GROUP_ID belum diset atau formatnya salah.");
    return { ok: true, skipped: "GROUP_NOT_CONFIGURED" };
  }

  if (!force) {
    const already = await prisma.auditLog.findFirst({
      where: { entity: AUDIT_ENTITY, entityId: dateKey },
      select: { id: true },
    });
    if (already) return { ok: true, skipped: "ALREADY_SENT" };
  }

  const classes = await AttendanceService.getAbsenteesByClass({ date });
  const message = buildDailyReportMessage(formatDateLabel(date), classes);

  const result = await sendGroupMessage({ groupId, message });
  if (!result.ok) {
    console.error(`[DailyReport] Gagal kirim: ${result.reason}`);
    return { ok: true, skipped: null, sent: false, reason: result.code };
  }

  await writeAudit(dateKey, `Laporan absensi harian terkirim ke grup: ${classes.length} kelas`);
  return { ok: true, skipped: null, sent: true };
}
