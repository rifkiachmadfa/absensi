# Scanner Bridge

Aplikasi Windows (ikon di dekat jam + jendela) yang menghubungkan **scanner meja**
(mis. EPPOS EP5300BT, Bluetooth atau USB) ke halaman **Absensi** di browser pada
PC yang sama. Bridge hanya mengantar teks QR mentah; validasi, deteksi duplikat,
status HADIR/TERLAMBAT, dan penyimpanan tetap 100% di `AttendanceService` server
Next.js lewat endpoint yang sama dengan kamera HP.

## Untuk guru / petugas (tanpa perintah, tanpa admin)

1. **Buka** `scanner-bridge.exe` (klik ganda). Ikon muncul di dekat jam.
2. **Tambah scanner**: tombol **＋ Tambah scanner**, ikuti langkahnya:
   - Scanner Bluetooth: nyalakan scanner dan aktifkan mode pairing → **Cari scanner Bluetooth** → pilih → **Hubungkan**. Kalau diminta PIN, biasanya `0000` atau `1234`.
   - Scanner USB, atau sudah terpasang di Windows sebelumnya: **Hubungkan lewat scan**, lalu scan satu barcode apa saja.
3. **Isi alamat halaman Absensi** (sekali): **Pengaturan → Alamat halaman Absensi**, mis. `https://absensi.sekolah.sch.id/absensi/scanner-fisik`.
   Situs itu otomatis diizinkan (tanpa kotak "Izinkan") dan tombol **Buka halaman Absensi** aktif. Centang
   **"Buka halaman ini otomatis saat Scanner Bridge dimulai"** bersama **"Jalankan otomatis saat Windows menyala"**:
   nyalakan PC, bridge dan halaman Absensi terbuka sendiri.
   (Cara lain: biarkan kosong, buka halaman Absensi manual, lalu klik **Izinkan** di kotak kuning.)
4. Header aplikasi berubah menjadi hijau "Tersambung ke halaman web". Halaman web menyambung ulang sendiri, jadi urutan
   buka (bridge dulu atau browser dulu) tidak masalah.

Menutup jendela (X) hanya menyembunyikannya ke tray; scanner tetap bekerja. **Keluar** ada di menu klik-kanan ikon tray.
**Pengaturan** menyediakan "Jalankan otomatis saat Windows menyala".

Status yang ditampilkan selalu berupa ikon + teks:
`✓ Siap` · `◌ Menghubungkan…` · `✕ Tidak terhubung` (nyalakan scanner / tekan trigger).
Banner di atas memberi tahu kalau Bluetooth komputer mati, ada situs meminta izin, atau port bentrok.

## Yang berubah dibanding versi console lama

| Sebelumnya | Sekarang |
|---|---|
| Console, harus ketik `--discover`, `--assign`, `--serve` | Aplikasi tray + jendela; CLI tetap ada untuk debugging |
| Pairing lewat Pengaturan Windows, salin nomor device manual | Wizard: deteksi Bluetooth, pairing (termasuk PIN), pendaftaran otomatis |
| Perlu `netsh http add urlacl` (admin) kalau `HttpListener` ditolak | Server TCP loopback sendiri: **tidak butuh admin** |
| Halaman web mana pun bisa menyambung ke `ws://127.0.0.1:8765` | Hanya situs di `allowedOrigins` (diizinkan lewat UI); Host header divalidasi |
| Config di sebelah `.exe` | `%LOCALAPPDATA%\ScannerBridge\scanner-map.json` (config lama disalin otomatis sekali) |
| Teks scan penuh di log | Disamarkan (`STD-8F72…(16)`); log harian di `%LOCALAPPDATA%\ScannerBridge\logs` |

Protokol WebSocket **kompatibel mundur**: `hello` / `scan` / `ping` tidak berubah. Tambahan: tiap scanner di `hello`
membawa `online` (boolean), dan `hello` dikirim ulang saat status berubah. Sisi web hanya perlu perubahan kecil di
`scanner-bridge-client.ts` dan `scanner-bridge-panel.tsx` (sudah termasuk).

## Struktur

```
scanner-bridge/
  ScannerBridge.sln
  src/
    ScannerBridge.Core/    net8.0, tanpa Windows & tanpa NuGet: config, ConfigStore, server WebSocket, ScanBurstDetector, Log
    ScannerBridge.App/     net8.0-windows10.0.19041.0: Raw Input, Bluetooth (WinRT), BridgeHost, UI WinForms, CLI
  tests/ScannerBridge.Tests/   tes otomatis untuk Core (console, tanpa paket)
  config/                  contoh & config lama (sumber migrasi)
```

## Build (Windows 10/11, .NET 8 SDK)

```powershell
cd scanner-bridge
dotnet run --project tests/ScannerBridge.Tests   # 41 tes harus lulus
dotnet build src/ScannerBridge.App                                       # cek kompilasi
dotnet publish src/ScannerBridge.App -c Release -o publish               # scanner-bridge.exe single-file, self-contained
```

Salin `publish\scanner-bridge.exe` ke PC meja absensi. Tidak ada instalasi, tidak ada admin.
CLI dari source: `dotnet run --project src/ScannerBridge.App -- --discover` (versi `dotnet run` menunggu sampai selesai;
`scanner-bridge.exe --discover` dari cmd bisa mencetak output setelah prompt kembali karena aplikasi bertipe WinExe).

## Keamanan

- Hanya bind `127.0.0.1`; host lain ditolak saat start. `ExclusiveAddressUse` mencegah proses lain merebut port.
- `Origin` wajib ada di `allowedOrigins` (klien tanpa header Origin, yakni alat lokal non-browser, tetap diterima; token opsional untuk kasus itu).
- `Host` harus `127.0.0.1:<port>` / `localhost:<port>` (anti DNS-rebinding). Halaman `/` hanya menjawab "Scanner Bridge aktif." tanpa header CORS.
- Token opsional dibandingkan constant-time. Bridge tidak pernah memegang credential Supabase.
- Cooldown/dedupe dan penentuan status tetap di web/server.

## ⚠️ Status verifikasi (baca sebelum produksi)

**Sudah diuji otomatis (Linux, `dotnet run --project tests/ScannerBridge.Tests`, 41 tes):** konfigurasi & migrasi,
`ConfigStore` (termasuk gagal-tulis dan 50 penambahan paralel), aturan status scanner, selisih device baru,
`ScanBurstDetector`, dan server WebSocket (handshake RFC 6455, Origin/Host/token, 3 browser × 300 scan bersamaan,
port bentrok, Stop/Start).

**BELUM pernah dikompilasi/dijalankan di Windows** (sandbox pengembangan tidak punya Windows): `ScannerBridge.App`
(WinForms, Raw Input, Bluetooth WinRT). Source-nya hanya dicek sintaksnya; error kompilasi kecil kemungkinan muncul pada
`dotnet build` pertama dan perlu diperbaiki. Setelah build berhasil, verifikasi di PC target:

1. Bluetooth: scanner dalam mode pairing **muncul di daftar** wizard; pairing berhasil; apakah scanner meminta PIN.
2. Setelah pairing, device HID **terdeteksi otomatis**; kalau tidak, jalur "scan satu barcode" menyelesaikannya.
3. Mati-nyalakan scanner: badge berganti `✕ Tidak terhubung` ↔ `✓ Siap`. (Belum diketahui apakah Windows menghapus
   device HID dari daftar Raw Input saat Bluetooth putus; aturan status memakai Bluetooth **dan** keberadaan device.)
4. Browser Chrome/Edge dari domain produksi: banner "Izinkan", lalu scan masuk ke halaman Absensi.
5. Safari memblokir `ws://` dari halaman `https://`; gunakan Chrome/Edge/Firefox di PC meja.
6. Layar HiDPI / skala 125-150%: tata letak tidak terpotong.

## Catatan teknis penting dari versi sebelumnya (tetap berlaku)

- EP5300BT = Bluetooth Classic HID. Kabel USB hanya untuk charging.
- VID/PID sama di semua unit; **Device Path** yang membedakan unit dan stabil setelah mati/nyala. Jangan *unpair*
  scanner di Windows setelah terdaftar (Device Path bisa berubah). Kalau terpaksa pasang ulang lewat aplikasi, entri lama
  diperbarui (dicocokkan lewat alamat Bluetooth), bukan digandakan.
- EP5300BT tidak mengirim terminator; selesai-scan dideteksi lewat jeda (`completionTimeoutMs`) atau panjang token
  (`defaultExpectedTokenLength: 16`, format `STD-XXXXXXXXXXXX`). Trigger yang ditahan lama mengirim token berulang; sudah dipotong jadi satu.
- Unit Bluetooth yang jauh butuh `completionTimeoutMs` lebih besar (mulai 250) di `scanner-map.json`.

## Troubleshooting

| Gejala | Penyebab / tindakan |
|---|---|
| "Port 8765 sedang dipakai" | Scanner Bridge lain / versi console lama masih jalan. Tutup, atau ganti port di Pengaturan (samakan `NEXT_PUBLIC_SCANNER_BRIDGE_URL`). |
| Halaman Absensi tidak mendeteksi scanner | Buka `http://127.0.0.1:8765` di browser: harus tampil "Scanner Bridge aktif." Lalu cek banner kuning "meminta izin". |
| Banner "meminta izin" muncul terus | Tekan **Izinkan**. "Abaikan" menyembunyikan sampai aplikasi dibuka ulang. |
| Scan terbaca tapi tidak masuk absensi | Scanner menampilkan "Scan terakhir tidak diterima": halaman Absensi belum terbuka/terhubung. |
| QR valid terbaca "tidak dikenali" berulang | Buffer terpotong: naikkan `completionTimeoutMs` scanner itu di `scanner-map.json`. |
| Ada masalah lain | Tab **Aktivitas** → **Salin log**, atau ambil file di `%LOCALAPPDATA%\ScannerBridge\logs`. |
