using ScannerBridge.Mapping;

namespace ScannerBridge.Tests;

internal static class ConfigTests
{
    private const string LegacyJson = """
    {
      "_comment": "abaikan",
      "websocket": { "host": "127.0.0.1", "port": 8765, "token": "", "_comment_token": "x" },
      "defaultCompletionTimeoutMs": 250,
      "defaultExpectedTokenLength": 16,
      "scanners": [
        { "id": "scanner-1", "devicePath": "\\\\?\\HID#A", "name": "Scanner Meja 1" },
        { "id": "scanner-4", "devicePath": "\\\\?\\HID#D", "name": "Scanner Meja 4", "completionTimeoutMs": 250 }
      ]
    }
    """;

    public static async Task RunAll()
    {
        Console.WriteLine("Config");

        await T.Run("config lama (tanpa field baru, dengan _comment) tetap terbaca", () =>
        {
            var dir = T.TempDir();
            var path = Path.Combine(dir, "scanner-map.json");
            File.WriteAllText(path, LegacyJson);

            var cfg = ScannerMapConfig.LoadOrDefault(path);
            T.Eq(2, cfg.Scanners.Count, "jumlah scanner");
            T.Eq(250, cfg.Scanners[1].CompletionTimeoutMs, "override per scanner");
            T.Eq(16, cfg.DefaultExpectedTokenLength, "expected length");
            T.Eq(0, cfg.AllowedOrigins.Count, "allowedOrigins default kosong");
            T.True(cfg.Scanners[0].BluetoothAddress is null, "alamat BT default null");
        });

        await T.Run("simpan lalu baca ulang tidak mengubah isi; field null tidak ditulis", () =>
        {
            var path = Path.Combine(T.TempDir(), "scanner-map.json");
            var cfg = new ScannerMapConfig();
            cfg.Scanners.Add(new ScannerEntry { Id = "scanner-1", DevicePath = "P1", Name = "A", BluetoothAddress = "AA:BB:CC:DD:EE:FF" });
            cfg.Save(path);

            var text = File.ReadAllText(path);
            T.True(!text.Contains("completionTimeoutMs"), "field null tidak boleh ditulis");
            T.True(!File.Exists(path + ".tmp"), "file .tmp harus sudah di-rename");

            var back = ScannerMapConfig.LoadOrDefault(path);
            T.Eq("AA:BB:CC:DD:EE:FF", back.Scanners[0].BluetoothAddress, "alamat BT");
        });

        await T.Run("file rusak dipindah ke .corrupt-*, bukan dihapus, dan config kosong dipakai", () =>
        {
            var dir = T.TempDir();
            var path = Path.Combine(dir, "scanner-map.json");
            File.WriteAllText(path, "{ ini bukan json");

            var cfg = ScannerMapConfig.LoadOrDefault(path);
            T.Eq(0, cfg.Scanners.Count, "config kosong");
            T.True(!File.Exists(path), "file asli dipindah");
            T.Eq(1, Directory.GetFiles(dir, "scanner-map.json.corrupt-*").Length, "backup ada");
        });

        await T.Run("port di luar rentang dinormalkan ke 8765", () =>
        {
            var cfg = new ScannerMapConfig();
            cfg.WebSocket.Port = 80;
            T.Eq(8765, cfg.Normalize().WebSocket.Port);
        });

        await T.Run("ConfigStore: id & nama otomatis, tidak menggandakan device yang sama", () =>
        {
            var store = new ConfigStore(Path.Combine(T.TempDir(), "m.json"), new ScannerMapConfig());
            var a = store.AddOrUpdateScanner("PATH-A");
            var b = store.AddOrUpdateScanner("PATH-B", "Meja Guru");
            var again = store.AddOrUpdateScanner("path-a", "Meja 1"); // beda huruf besar/kecil

            T.Eq("scanner-1", a.Id); T.Eq("scanner-2", b.Id);
            T.Eq("Meja Guru", b.Name);
            T.Eq(2, store.Current.Scanners.Count, "tidak boleh duplikat");
            T.Eq("scanner-1", again.Id);
            T.Eq("Meja 1", store.Current.Scanners[0].Name, "nama diperbarui");
        });

        await T.Run("ConfigStore: pasang ulang (path baru, alamat BT sama) memperbarui entri lama", () =>
        {
            var store = new ConfigStore(Path.Combine(T.TempDir(), "m.json"), new ScannerMapConfig());
            store.AddOrUpdateScanner("OLD", "Meja 1", "aa-bb-cc-dd-ee-ff", "EP5300BT");
            var updated = store.AddOrUpdateScanner("NEW", null, "AA:BB:CC:DD:EE:FF");

            T.Eq(1, store.Current.Scanners.Count, "tidak boleh jadi dua");
            T.Eq("NEW", store.Current.Scanners[0].DevicePath, "path diperbarui");
            T.Eq("Meja 1", updated.Name, "nama lama dipertahankan");
            T.Eq("AA:BB:CC:DD:EE:FF", store.Current.Scanners[0].BluetoothAddress, "alamat dinormalkan");
        });

        await T.Run("ConfigStore: id yang dihapus dipakai ulang (terkecil yang kosong)", () =>
        {
            var store = new ConfigStore(Path.Combine(T.TempDir(), "m.json"), new ScannerMapConfig());
            store.AddOrUpdateScanner("A"); store.AddOrUpdateScanner("B"); store.AddOrUpdateScanner("C");
            T.True(store.RemoveScanner("scanner-2"), "hapus berhasil");
            T.True(!store.RemoveScanner("scanner-2"), "hapus kedua gagal");
            T.Eq("scanner-2", store.AddOrUpdateScanner("D").Id);
        });

        await T.Run("ConfigStore: rename menolak nama kosong & memotong nama terlalu panjang", () =>
        {
            var store = new ConfigStore(Path.Combine(T.TempDir(), "m.json"), new ScannerMapConfig());
            store.AddOrUpdateScanner("A");
            T.True(!store.RenameScanner("scanner-1", "   "), "nama kosong ditolak");
            T.True(store.RenameScanner("scanner-1", new string('x', 100)), "nama panjang diterima");
            T.Eq(ConfigStore.MaxNameLength, store.Current.Scanners[0].Name.Length, "dipotong");
            T.True(!store.RenameScanner("tidak-ada", "x"), "id tak dikenal");
        });

        await T.Run("ConfigStore: perubahan tersimpan ke disk dan event Changed menyala", () =>
        {
            var path = Path.Combine(T.TempDir(), "m.json");
            var store = new ConfigStore(path, new ScannerMapConfig());
            var fired = 0;
            store.Changed += _ => fired++;

            store.AddOrUpdateScanner("A", "Satu");
            T.Eq(1, fired, "Changed");
            T.Eq("Satu", ScannerMapConfig.LoadOrDefault(path).Scanners[0].Name, "terbaca dari disk");
        });

        await T.Run("ConfigStore: gagal tulis TIDAK mengubah Current", () =>
        {
            var blocker = Path.Combine(T.TempDir(), "file");
            File.WriteAllText(blocker, "x");
            var store = new ConfigStore(Path.Combine(blocker, "m.json"), new ScannerMapConfig()); // "folder" adalah file biasa

            var threw = false;
            try { store.AddOrUpdateScanner("A"); } catch { threw = true; }
            T.True(threw, "harus melempar");
            T.Eq(0, store.Current.Scanners.Count, "Current tetap kosong");
        });

        await T.Run("ConfigStore: 50 penambahan paralel -> 50 id unik, file valid", () =>
        {
            var path = Path.Combine(T.TempDir(), "m.json");
            var store = new ConfigStore(path, new ScannerMapConfig());
            Parallel.For(0, 50, i => store.AddOrUpdateScanner($"PATH-{i}"));

            T.Eq(50, store.Current.Scanners.Select(s => s.Id).Distinct().Count(), "id unik");
            T.Eq(50, ScannerMapConfig.LoadOrDefault(path).Scanners.Count, "file konsisten");
        });

        await T.Run("NormalizeOrigin: hanya http/https, huruf kecil, tanpa path", () =>
        {
            T.Eq("https://absensi.sekolah.sch.id", ConfigStore.NormalizeOrigin("HTTPS://Absensi.Sekolah.sch.id/"));
            T.Eq("http://localhost:3000", ConfigStore.NormalizeOrigin("http://localhost:3000/dashboard?x=1"));
            T.True(ConfigStore.NormalizeOrigin("null") is null, "\"null\"");
            T.True(ConfigStore.NormalizeOrigin("file:///C:/a.html") is null, "file://");
            T.True(ConfigStore.NormalizeOrigin("ftp://x") is null, "ftp");
            T.True(ConfigStore.NormalizeOrigin("") is null, "kosong");
        });

        await T.Run("AllowOrigin idempotent; IsOriginAllowed membandingkan versi ternormalisasi", () =>
        {
            var store = new ConfigStore(Path.Combine(T.TempDir(), "m.json"), new ScannerMapConfig());
            T.True(store.AllowOrigin("https://Absensi.example.com/"), "pertama");
            T.True(!store.AllowOrigin("https://absensi.example.com"), "kedua = sudah ada");
            T.True(store.IsOriginAllowed("https://ABSENSI.example.com"), "case-insensitive");
            T.True(!store.IsOriginAllowed("https://absensi.example.com:8443"), "port beda = situs beda");
            T.True(!store.IsOriginAllowed("https://evil.example"), "situs lain");
            T.True(store.RemoveOrigin("https://absensi.example.com"), "hapus");
            T.True(!store.IsOriginAllowed("https://absensi.example.com"), "sudah dihapus");
        });

        await T.Run("NormalizeBluetoothAddress menerima berbagai format", () =>
        {
            T.Eq("AA:BB:CC:DD:EE:FF", ConfigStore.NormalizeBluetoothAddress("aabbccddeeff"));
            T.Eq("AA:BB:CC:DD:EE:FF", ConfigStore.NormalizeBluetoothAddress("AA-BB-CC-DD-EE-FF"));
            T.True(ConfigStore.NormalizeBluetoothAddress("AA:BB") is null, "terlalu pendek");
            T.True(ConfigStore.NormalizeBluetoothAddress(null) is null, "null");
        });

        await T.Run("SetWebApp: menyimpan alamat, otomatis mengizinkan origin-nya, dan bertahan setelah dibuka ulang", () =>
        {
            var path = Path.Combine(T.TempDir(), "m.json");
            var store = new ConfigStore(path, new ScannerMapConfig());

            T.True(store.SetWebApp("https://Absensi.Sekolah.sch.id/absensi/scanner-fisik", openOnStart: true), "alamat valid diterima");
            T.True(store.IsOriginAllowed("https://absensi.sekolah.sch.id"), "origin otomatis diizinkan (tanpa kotak Izinkan)");
            T.True(store.Current.OpenWebAppOnStart, "buka otomatis aktif");

            var reloaded = ScannerMapConfig.LoadOrDefault(path);
            T.Eq("https://absensi.sekolah.sch.id/absensi/scanner-fisik", reloaded.WebAppUrl, "alamat tersimpan");
            T.True(reloaded.OpenWebAppOnStart, "pilihan tersimpan");
            T.Eq(1, reloaded.AllowedOrigins.Count, "origin tidak digandakan");

            store.SetWebApp("https://absensi.sekolah.sch.id/lain", openOnStart: false); // alamat berbeda, origin sama
            T.Eq(1, store.Current.AllowedOrigins.Count, "origin sama tidak ditambah lagi");
        });

        await T.Run("SetWebApp: alamat tidak valid ditolak tanpa mengubah config; alamat kosong hanya menghapus alamat", () =>
        {
            var store = new ConfigStore(Path.Combine(T.TempDir(), "m.json"), new ScannerMapConfig());
            store.SetWebApp("https://a.example/absensi", true);

            foreach (var bad in new[] { "bukan url", "javascript:alert(1)", "file:///C:/x.html", "ftp://a.example" })
                T.True(!store.SetWebApp(bad, true), $"harus ditolak: {bad}");
            T.Eq("https://a.example/absensi", store.Current.WebAppUrl, "alamat lama tidak berubah");

            T.True(store.SetWebApp("  ", true), "kosong diterima (menghapus)");
            T.True(store.Current.WebAppUrl is null, "alamat dihapus");
            T.True(!store.Current.OpenWebAppOnStart, "buka otomatis mati tanpa alamat");
            T.True(store.IsOriginAllowed("https://a.example"), "izin lama TIDAK dicabut");
        });

        await T.Run("alamat tulisan tangan yang tidak valid di file dibuang saat dibaca", () =>
        {
            var path = Path.Combine(T.TempDir(), "m.json");
            File.WriteAllText(path, "{ \"webAppUrl\": \"javascript:alert(1)\", \"openWebAppOnStart\": true }");
            T.True(ScannerMapConfig.LoadOrDefault(path).WebAppUrl is null, "skema berbahaya dibuang");
        });

        await T.Run("UpdateWebSocket memvalidasi rentang port", async () =>
        {
            var store = new ConfigStore(Path.Combine(T.TempDir(), "m.json"), new ScannerMapConfig());
            store.UpdateWebSocket(9000, " rahasia ");
            T.Eq(9000, store.Current.WebSocket.Port); T.Eq("rahasia", store.Current.WebSocket.Token);
            await T.Throws<ArgumentOutOfRangeException>(() => { store.UpdateWebSocket(80, ""); return Task.CompletedTask; }, "port 80");
        });
    }
}
