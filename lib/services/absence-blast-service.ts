// lib/services/absence-blast-service.ts
import "server-only";
import { prisma } from "@/lib/prisma";
import { AuditAction } from "@/app/generated/prisma/client";
import { AttendanceService, isNonSchoolDay } from "@/lib/services/attendance-service";
import { buildUnrecordedClassMessage, sendGroupMessage } from "@/lib/services/whatsapp-service";

// Blast WhatsApp "siswa belum absen" ke SATU grup, 1 pesan per kelas
// (docs/whatsapp-blast.md Section 46). Dipanggil HANYA oleh cron
// (app/api/cron/blast-belum-absen/route.ts), tidak pernah dari UI/scan.
//
// Prinsip yang tetap dipakai dari dokumen utama:
// - Section 10/11: tanpa queue, tanpa retry otomatis, tanpa Promise.all()
//   -- pesan dikirim SEKUENSIAL dengan jeda acak (anti-banned, Section 3.1).
// - Section 24: tanpa tabel log pesan; hasil dicatat ke AuditLog yang ada.
// - Section 19/45.5: token tidak pernah dibaca/di-log di sini (hanya di
//   whatsapp-service.ts).

const TIMEZONE = "Asia/Jakarta";
const AUDIT_ENTITY = "AbsenceBlast";

// ID grup WhatsApp format Fonnte (docs.fonnte.com: target = "group id",
// contoh "123xxx@g.us"). Divalidasi ketat supaya salah isi env (mis. diisi
// nomor pribadi) TIDAK PERNAH mengirim daftar nama siswa ke orang yang salah.
const GROUP_ID_PATTERN = /^\d+(-\d+)?@g\.us$/;

// Jeda antar pesan (ms). Mengirim 14 pesan beruntun tanpa jeda ke grup yang
// sama adalah pola yang paling mudah dianggap spam oleh WhatsApp.
const MIN_DELAY_MS = 2_000;
const MAX_DELAY_MS = 4_000;

// Berhenti kalau gagal berturut-turut sebanyak ini (mis. device Fonnte
// disconnect) -- tidak ada gunanya menghajar API 14 kali.
const MAX_CONSECUTIVE_FAILURES = 3;

export type AbsenceBlastResult =
  | {
      ok: true;
      skipped: "NON_SCHOOL_DAY" | "GROUP_NOT_CONFIGURED" | "ALREADY_SENT" | "EVERYONE_RECORDED";
    }
  | {
      ok: true;
      skipped: null;
      classesWithAbsentees: number;
      sent: number;
      failed: number;
      aborted: "NO_ACTIVE_SENDER" | "TOO_MANY_FAILURES" | null;
    };

function sleep(ms: number) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function randomDelay() {
  return MIN_DELAY_MS + Math.floor(Math.random() * (MAX_DELAY_MS - MIN_DELAY_MS));
}

// `date` = date-only midnight UTC yang mewakili tanggal kalender Jakarta
// (getTodayDateOnly()), jadi diformat dengan timeZone "UTC" supaya tidak
// bergeser sehari.
function formatDateLabel(date: Date): string {
  return new Intl.DateTimeFormat("id-ID", {
    timeZone: "UTC",
    weekday: "long",
    day: "numeric",
    month: "long",
    year: "numeric",
  }).format(date);
}

function formatNowJakartaHHmm(): string {
  return new Intl.DateTimeFormat("en-GB", {
    timeZone: TIMEZONE,
    hour: "2-digit",
    minute: "2-digit",
    hour12: false,
  }).format(new Date());
}

async function writeAudit(action: AuditAction, entityId: string, description: string) {
  try {
    await prisma.auditLog.create({
      data: { userId: null, action, entity: AUDIT_ENTITY, entityId, description },
    });
  } catch (error) {
    // Audit gagal tidak boleh membatalkan blast yang sedang berjalan.
    console.error("[AbsenceBlast] Gagal menulis audit log:", error);
  }
}

export async function runAbsenceBlast(params: {
  date: Date; // date-only, getTodayDateOnly()
  force?: boolean; // lewati guard "sudah terkirim hari ini" (rerun manual)
}): Promise<AbsenceBlastResult> {
  const { date, force = false } = params;
  const dateKey = date.toISOString().slice(0, 10);

  // Cron berjalan SETIAP hari (lihat vercel.json) -- guard ini yang membuat
  // Sabtu/Minggu/hari libur no-op, sama seperti auto-ALPHA.
  if (await isNonSchoolDay(date)) {
    return { ok: true, skipped: "NON_SCHOOL_DAY" };
  }

  const groupId = process.env.FONNTE_ABSENCE_GROUP_ID?.trim();
  if (!groupId || !GROUP_ID_PATTERN.test(groupId)) {
    console.warn(
      "[AbsenceBlast] Skip: FONNTE_ABSENCE_GROUP_ID belum diset atau formatnya salah (harus seperti 120363xxxxxxxxxx@g.us)."
    );
    return { ok: true, skipped: "GROUP_NOT_CONFIGURED" };
  }

  // Vercel Cron bisa mengirim event yang sama lebih dari sekali. Tanpa tabel
  // log pesan (Section 24), AuditLog dipakai sebagai penanda "blast hari ini
  // sudah dimulai".
  if (!force) {
    const alreadyStarted = await prisma.auditLog.findFirst({
      where: { entity: AUDIT_ENTITY, entityId: dateKey, action: AuditAction.CREATE },
      select: { id: true },
    });
    if (alreadyStarted) return { ok: true, skipped: "ALREADY_SENT" };
  }

  const classes = await AttendanceService.getUnrecordedByClass({ date });
  if (classes.length === 0) {
    return { ok: true, skipped: "EVERYONE_RECORDED" };
  }

  // Tandai SEBELUM mengirim: kalau ada event ganda, yang kedua akan melihat
  // penanda ini. (Bukan lock atomik -- dua invokasi yang benar-benar
  // simultan tetap secara teori bisa lolos; dapat diterima untuk skala ini.)
  await writeAudit(
    AuditAction.CREATE,
    dateKey,
    `Blast WhatsApp siswa belum absen dimulai: ${classes.length} kelas${force ? " (dijalankan ulang manual)" : ""}`
  );

  const dateLabel = formatDateLabel(date);
  const timeLabel = formatNowJakartaHHmm();

  let sent = 0;
  let failed = 0;
  let consecutiveFailures = 0;
  let aborted: "NO_ACTIVE_SENDER" | "TOO_MANY_FAILURES" | null = null;

  // Sekuensial, bukan Promise.all() (Section 11).
  for (let i = 0; i < classes.length; i++) {
    const kelas = classes[i];

    const result = await sendGroupMessage({
      groupId,
      message: buildUnrecordedClassMessage({
        className: kelas.className,
        homeroomTeacherName: kelas.homeroomTeacherName,
        totalSiswa: kelas.totalSiswa,
        studentNames: kelas.studentNames,
        dateLabel,
        timeLabel,
      }),
    });

    if (result.ok) {
      sent += 1;
      consecutiveFailures = 0;
    } else {
      failed += 1;
      consecutiveFailures += 1;
      // Hanya nama kelas + alasan -- tanpa nama siswa & tanpa token.
      console.error(`[AbsenceBlast] Gagal kirim kelas ${kelas.className}: ${result.reason}`);

      if (result.code === "NO_ACTIVE_SENDER") {
        aborted = "NO_ACTIVE_SENDER";
        break;
      }
      if (consecutiveFailures >= MAX_CONSECUTIVE_FAILURES) {
        aborted = "TOO_MANY_FAILURES";
        break;
      }
    }

    if (i < classes.length - 1) await sleep(randomDelay());
  }

  await writeAudit(
    AuditAction.UPDATE,
    dateKey,
    `Blast WhatsApp siswa belum absen selesai: ${sent} terkirim, ${failed} gagal dari ${classes.length} kelas` +
      (aborted ? ` (dihentikan: ${aborted})` : "")
  );

  return {
    ok: true,
    skipped: null,
    classesWithAbsentees: classes.length,
    sent,
    failed,
    aborted,
  };
}
