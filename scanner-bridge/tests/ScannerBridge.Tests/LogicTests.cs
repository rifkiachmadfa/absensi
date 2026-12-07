using ScannerBridge.Logging;
using ScannerBridge.Mapping;
using ScannerBridge.Models;
using ScannerBridge.Scanning;

namespace ScannerBridge.Tests;

internal static class LogicTests
{
    public static async Task RunAll()
    {
        Console.WriteLine("Logika");

        await T.Run("ScannerStateResolver: tabel kebenaran", () =>
        {
            T.Eq(ScannerState.Ready, ScannerStateResolver.Resolve(rawPresent: true, btConnected: null), "USB / mapping lama, HID ada");
            T.Eq(ScannerState.Ready, ScannerStateResolver.Resolve(true, true), "BT terhubung + HID ada");
            T.Eq(ScannerState.Offline, ScannerStateResolver.Resolve(true, false), "BT terputus walau HID masih tercatat");
            T.Eq(ScannerState.Connecting, ScannerStateResolver.Resolve(false, true), "BT terhubung, HID belum muncul");
            T.Eq(ScannerState.Offline, ScannerStateResolver.Resolve(false, null), "tidak ada sinyal sama sekali");
            T.Eq(ScannerState.Offline, ScannerStateResolver.Resolve(false, false), "semua mati");
        });

        await T.Run("DeviceDiff: hanya keyboard baru yang belum ter-mapping", () =>
        {
            var cfg = new ScannerMapConfig();
            cfg.Scanners.Add(new ScannerEntry { Id = "scanner-1", DevicePath = "MAPPED" });
            var before = new[] { "KEYBOARD-LAPTOP", "MOUSE" };
            var now = new[]
            {
                new DiscoveredDevice("KEYBOARD-LAPTOP", "1", "1", 1),
                new DiscoveredDevice("mapped", "1", "1", 1),            // sudah ter-mapping (beda huruf)
                new DiscoveredDevice("MOUSE-BARU", "1", "1", 0),         // bukan keyboard
                new DiscoveredDevice("SCANNER-BARU", "045E", "0040", 1),
            };

            var found = DeviceDiff.FindNewKeyboards(before, now, cfg);
            T.Eq(1, found.Count, "jumlah");
            T.Eq("SCANNER-BARU", found[0].DevicePath);
        });

        await T.Run("ScanBurstDetector: scanner (16 tombol @10ms) terdeteksi", () =>
        {
            var d = new ScanBurstDetector();
            var t = DateTime.UtcNow; var hit = false;
            for (var i = 0; i < 16; i++) hit |= d.Feed(1, t.AddMilliseconds(i * 10));
            T.True(hit, "burst scanner harus terdeteksi");
        });

        await T.Run("ScanBurstDetector: scanner Bluetooth dengan jitter (rata-rata ~40ms, sesekali 120ms) tetap terdeteksi", () =>
        {
            var d = new ScanBurstDetector();
            var t = DateTime.UtcNow; var hit = false; var ms = 0;
            var gaps = new[] { 20, 25, 120, 15, 20, 30, 110, 10, 20, 25, 15, 20, 20, 30, 15 };
            hit |= d.Feed(1, t);
            foreach (var g in gaps) { ms += g; hit |= d.Feed(1, t.AddMilliseconds(ms)); }
            T.True(hit, "jitter BT wajar harus lolos");
        });

        await T.Run("ScanBurstDetector: orang mengetik (16 tombol @150ms) TIDAK terdeteksi", () =>
        {
            var d = new ScanBurstDetector();
            var t = DateTime.UtcNow; var hit = false;
            for (var i = 0; i < 16; i++) hit |= d.Feed(1, t.AddMilliseconds(i * 150));
            T.True(!hit, "mengetik manusia harus ditolak");
        });

        await T.Run("ScanBurstDetector: ketukan cepat tapi pendek (<8 tombol) TIDAK terdeteksi", () =>
        {
            var d = new ScanBurstDetector();
            var t = DateTime.UtcNow; var hit = false;
            for (var i = 0; i < 7; i++) hit |= d.Feed(1, t.AddMilliseconds(i * 10));
            T.True(!hit, "7 tombol belum cukup");
        });

        await T.Run("ScanBurstDetector: jeda >300ms memutus rentetan; device dihitung terpisah", () =>
        {
            var d = new ScanBurstDetector();
            var t = DateTime.UtcNow; var hit = false;
            for (var i = 0; i < 6; i++) hit |= d.Feed(1, t.AddMilliseconds(i * 10));
            for (var i = 0; i < 6; i++) hit |= d.Feed(1, t.AddMilliseconds(1000 + i * 10)); // putus lalu 6 lagi
            T.True(!hit, "6+6 terpisah tidak boleh digabung");

            var d2 = new ScanBurstDetector();
            var hitB = false;
            for (var i = 0; i < 16; i++)
            {
                T.True(!d2.Feed(100, t.AddMilliseconds(i * 400)), "laptop mengetik lambat");   // device 100 = keyboard laptop
                hitB |= d2.Feed(200, t.AddMilliseconds(i * 10 + 1));                            // device 200 = scanner
            }
            T.True(hitB, "scanner tetap terdeteksi walau device lain aktif bersamaan");
        });

        await T.Run("Log.Mask tidak membuka token utuh", () =>
        {
            var masked = Log.Mask("STD-8F72A91C1234");
            T.True(!masked.Contains("A91C1234"), "bagian belakang harus tersamar");
            T.True(masked.Contains("(16)"), "panjang tetap informatif");
            T.Eq("(kosong)", Log.Mask(""));
        });
    }
}
