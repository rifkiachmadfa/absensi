using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ScannerBridge.Mapping;
using ScannerBridge.Networking;

namespace ScannerBridge.Tests;

internal static class WebSocketTests
{
    private const string Site = "http://localhost:3000";

    private sealed class Rig : IDisposable
    {
        public ConfigStore Store { get; }
        public LocalWebSocketServer Server { get; }
        public int Port { get; }
        public List<ScannerAnnounce> Scanners { get; } = [new("scanner-1", "Scanner Meja 1", true), new("scanner-2", "Scanner Meja 2", false)];
        public List<string> Blocked { get; } = [];

        public Rig(string token = "", bool allowSite = true)
        {
            Port = FreePort();
            var cfg = new ScannerMapConfig();
            cfg.WebSocket.Port = Port;
            cfg.WebSocket.Token = token;
            if (allowSite) cfg.AllowedOrigins.Add(Site);
            Store = new ConfigStore(Path.Combine(T.TempDir(), "m.json"), cfg);
            Server = new LocalWebSocketServer(Store, () => Scanners.ToList());
            Server.OriginBlocked += o => { lock (Blocked) Blocked.Add(o); };
            Server.Start();
        }

        public Uri Url => new($"ws://127.0.0.1:{Port}/");

        public async Task<ClientWebSocket> ConnectAsync(string? origin = Site)
        {
            var ws = new ClientWebSocket();
            if (origin is not null) ws.Options.SetRequestHeader("Origin", origin);
            using var cts = new CancellationTokenSource(3000);
            await ws.ConnectAsync(Url, cts.Token);
            return ws;
        }

        public void Dispose() => Server.Dispose();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static async Task<JsonElement> ReceiveAsync(ClientWebSocket ws, int timeoutMs = 3000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        var buffer = new byte[8192];
        var r = await ws.ReceiveAsync(buffer, cts.Token);
        if (r.MessageType == WebSocketMessageType.Close) throw new Exception("Server menutup koneksi: " + ws.CloseStatusDescription);
        return JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, r.Count)).RootElement.Clone();
    }

    /// <summary>Kirim request mentah lewat TCP dan kembalikan seluruh respons header+body sebagai teks.</summary>
    private static async Task<string> RawAsync(int port, string request)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));

        using var cts = new CancellationTokenSource(3000);
        var sb = new StringBuilder();
        var buf = new byte[4096];
        try
        {
            int n;
            while ((n = await stream.ReadAsync(buf, cts.Token)) > 0)
            {
                sb.Append(Encoding.Latin1.GetString(buf, 0, n));
                if (sb.ToString().Contains("\r\n\r\n") && sb.ToString().StartsWith("HTTP/1.1 101")) break;
            }
        }
        catch (OperationCanceledException) { }
        return sb.ToString();
    }

    private static string Get(int port, string path = "/", string? host = null, string extra = "") =>
        $"GET {path} HTTP/1.1\r\nHost: {host ?? $"127.0.0.1:{port}"}\r\n{extra}Connection: close\r\n\r\n";

    private static string Upgrade(int port, string key, string? origin, string? host = null, string version = "13") =>
        $"GET / HTTP/1.1\r\nHost: {host ?? $"127.0.0.1:{port}"}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
        $"Sec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: {version}\r\n" +
        (origin is null ? "" : $"Origin: {origin}\r\n") + "\r\n";

    public static async Task RunAll()
    {
        Console.WriteLine("WebSocket server");

        await T.Run("handshake byte-level: Sec-WebSocket-Accept sesuai contoh RFC 6455", async () =>
        {
            using var rig = new Rig();
            var resp = await RawAsync(rig.Port, Upgrade(rig.Port, "dGhlIHNhbXBsZSBub25jZQ==", Site));
            T.True(resp.StartsWith("HTTP/1.1 101"), "status 101, dapat: " + resp.Split('\n')[0]);
            T.True(resp.Contains("Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo="), "accept key RFC");
        });

        await T.Run("browser dari situs yang diizinkan menerima 'hello' berisi scanner + status online", async () =>
        {
            using var rig = new Rig();
            using var ws = await rig.ConnectAsync();
            var hello = await ReceiveAsync(ws);

            T.Eq("hello", hello.GetProperty("type").GetString());
            var scanners = hello.GetProperty("scanners").EnumerateArray().ToList();
            T.Eq(2, scanners.Count, "jumlah scanner");
            T.Eq("scanner-1", scanners[0].GetProperty("id").GetString());
            T.True(scanners[0].GetProperty("online").GetBoolean(), "scanner-1 online");
            T.True(!scanners[1].GetProperty("online").GetBoolean(), "scanner-2 offline");
        });

        await T.Run("siaran scan: field sesuai protokol lama (type/scannerId/scannerName/text/timestampUtc)", async () =>
        {
            using var rig = new Rig();
            using var ws = await rig.ConnectAsync();
            await ReceiveAsync(ws); // hello

            var when = new DateTime(2026, 8, 29, 6, 52, 17, DateTimeKind.Utc);
            await rig.Server.BroadcastScanAsync(new ScanBroadcast("scanner-1", "Scanner Meja 1", "STD-8F72A91C1234", when));
            var scan = await ReceiveAsync(ws);

            T.Eq("scan", scan.GetProperty("type").GetString());
            T.Eq("scanner-1", scan.GetProperty("scannerId").GetString());
            T.Eq("Scanner Meja 1", scan.GetProperty("scannerName").GetString());
            T.Eq("STD-8F72A91C1234", scan.GetProperty("text").GetString());
            T.True(scan.GetProperty("timestampUtc").GetString()!.StartsWith("2026-08-29T06:52:17"), "timestamp ISO");
        });

        await T.Run("BroadcastScannersAsync mengirim 'hello' baru dengan status terbaru", async () =>
        {
            using var rig = new Rig();
            using var ws = await rig.ConnectAsync();
            await ReceiveAsync(ws);

            rig.Scanners[1] = rig.Scanners[1] with { Online = true };
            await rig.Server.BroadcastScannersAsync();
            var update = await ReceiveAsync(ws);

            T.Eq("hello", update.GetProperty("type").GetString());
            T.True(update.GetProperty("scanners").EnumerateArray().All(s => s.GetProperty("online").GetBoolean()), "semua online");
        });

        await T.Run("situs yang belum diizinkan ditolak, dilaporkan, lalu diterima setelah di-Izinkan", async () =>
        {
            using var rig = new Rig(allowSite: false);

            await T.Throws<WebSocketException>(async () => { using var ws = await rig.ConnectAsync(); }, "origin belum diizinkan");
            T.Eq(1, rig.Blocked.Count, "OriginBlocked menyala");
            T.Eq(Site, rig.Blocked[0], "origin ternormalisasi");

            rig.Store.AllowOrigin(Site);
            using var ok = await rig.ConnectAsync();
            T.Eq("hello", (await ReceiveAsync(ok)).GetProperty("type").GetString());
        });

        await T.Run("situs asing ditolak walau ada situs lain yang diizinkan; 'null' origin ditolak", async () =>
        {
            using var rig = new Rig();
            await T.Throws<WebSocketException>(async () => { using var ws = await rig.ConnectAsync("https://evil.example"); }, "situs asing");
            var resp = await RawAsync(rig.Port, Upgrade(rig.Port, "dGhlIHNhbXBsZSBub25jZQ==", "null"));
            T.True(resp.StartsWith("HTTP/1.1 403"), "origin null -> 403, dapat: " + resp.Split('\n')[0]);
        });

        await T.Run("notifikasi origin diredam (throttle) supaya UI tidak dibanjiri reconnect", async () =>
        {
            using var rig = new Rig(allowSite: false);
            for (var i = 0; i < 5; i++)
                await T.Throws<WebSocketException>(async () => { using var ws = await rig.ConnectAsync("https://reconnect.example"); }, "ditolak");
            T.Eq(1, rig.Blocked.Count, "hanya satu notifikasi");
        });

        await T.Run("klien tanpa header Origin (alat lokal non-browser) diterima", async () =>
        {
            using var rig = new Rig();
            using var ws = await rig.ConnectAsync(origin: null);
            T.Eq("hello", (await ReceiveAsync(ws)).GetProperty("type").GetString());
        });

        await T.Run("Host selain 127.0.0.1/localhost ditolak (anti DNS-rebinding)", async () =>
        {
            using var rig = new Rig();
            var upgrade = await RawAsync(rig.Port, Upgrade(rig.Port, "dGhlIHNhbXBsZSBub25jZQ==", Site, host: $"evil.example:{rig.Port}"));
            T.True(upgrade.StartsWith("HTTP/1.1 403"), "upgrade dengan Host asing, dapat: " + upgrade.Split('\n')[0]);
            var plain = await RawAsync(rig.Port, Get(rig.Port, host: "evil.example"));
            T.True(plain.StartsWith("HTTP/1.1 403"), "GET dengan Host asing");
            var localhost = await RawAsync(rig.Port, Get(rig.Port, host: $"localhost:{rig.Port}"));
            T.True(localhost.StartsWith("HTTP/1.1 200"), "localhost boleh");
        });

        await T.Run("GET biasa: / -> 200 'aktif' tanpa header CORS; path lain 404; POST 405", async () =>
        {
            using var rig = new Rig();
            var ok = await RawAsync(rig.Port, Get(rig.Port, "/", extra: "Origin: https://evil.example\r\n"));
            T.True(ok.StartsWith("HTTP/1.1 200") && ok.Contains("Scanner Bridge aktif"), "halaman cek");
            T.True(!ok.Contains("Access-Control-Allow-Origin", StringComparison.OrdinalIgnoreCase), "tanpa CORS");
            T.True((await RawAsync(rig.Port, Get(rig.Port, "/rahasia"))).StartsWith("HTTP/1.1 404"), "404");
            T.True((await RawAsync(rig.Port, $"POST / HTTP/1.1\r\nHost: 127.0.0.1:{rig.Port}\r\n\r\n")).StartsWith("HTTP/1.1 405"), "405");
        });

        await T.Run("request rusak: key tidak valid -> 400, versi salah -> 426, header kebesaran -> ditutup", async () =>
        {
            using var rig = new Rig();
            T.True((await RawAsync(rig.Port, Upgrade(rig.Port, "bukan-base64!!", Site))).StartsWith("HTTP/1.1 400"), "key rusak");
            var v = await RawAsync(rig.Port, Upgrade(rig.Port, "dGhlIHNhbXBsZSBub25jZQ==", Site, version: "8"));
            T.True(v.StartsWith("HTTP/1.1 426") && v.Contains("Sec-WebSocket-Version: 13"), "versi salah");
            var big = await RawAsync(rig.Port, Get(rig.Port, extra: "X-Besar: " + new string('a', 9000) + "\r\n"));
            T.True(!big.StartsWith("HTTP/1.1 200"), "header 9KB tidak boleh dilayani");
        });

        await T.Run("token: benar -> hello; salah -> ditutup tanpa hello", async () =>
        {
            using var rig = new Rig(token: "rahasia-123");

            using var good = await rig.ConnectAsync();
            await good.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"auth\",\"token\":\"rahasia-123\"}"), WebSocketMessageType.Text, true, CancellationToken.None);
            T.Eq("hello", (await ReceiveAsync(good)).GetProperty("type").GetString());

            using var bad = await rig.ConnectAsync();
            await bad.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"auth\",\"token\":\"salah\"}"), WebSocketMessageType.Text, true, CancellationToken.None);
            var threw = false;
            try { await ReceiveAsync(bad); } catch { threw = true; }
            T.True(threw, "klien dengan token salah tidak boleh menerima hello");
            T.Eq(1, rig.Server.ConnectedClientCount, "hanya klien yang benar terdaftar");
        });

        await T.Run("jumlah browser tersambung dilaporkan naik-turun lewat event", async () =>
        {
            using var rig = new Rig();
            var counts = new List<int>();
            rig.Server.ClientCountChanged += c => { lock (counts) counts.Add(c); };

            var ws = await rig.ConnectAsync();
            await ReceiveAsync(ws);
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
            ws.Dispose();

            for (var i = 0; i < 50 && rig.Server.ConnectedClientCount > 0; i++) await Task.Delay(50);
            T.Eq(0, rig.Server.ConnectedClientCount, "kembali 0");
            T.True(counts.Contains(1) && counts[^1] == 0, "urutan event: " + string.Join(",", counts));
        });

        await T.Run("siaran bersamaan (3 browser x 300 scan dari 20 task + ping) tidak ada yang hilang / tabrakan kirim", async () =>
        {
            using var rig = new Rig();
            var clients = new List<ClientWebSocket>();
            for (var i = 0; i < 3; i++) { var c = await rig.ConnectAsync(); await ReceiveAsync(c); clients.Add(c); }

            const int total = 300;
            var received = clients.Select(c => Task.Run(async () =>
            {
                var scans = 0;
                var buffer = new byte[4096];
                using var cts = new CancellationTokenSource(15000);
                while (scans < total)
                {
                    var r = await c.ReceiveAsync(buffer, cts.Token);
                    using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, r.Count));
                    if (doc.RootElement.GetProperty("type").GetString() == "scan") scans++;
                }
                return scans;
            })).ToArray();

            var senders = Enumerable.Range(0, 20).Select(t => Task.Run(async () =>
            {
                for (var i = 0; i < total / 20; i++)
                {
                    await rig.Server.BroadcastScanAsync(new ScanBroadcast("scanner-1", "S1", $"STD-{t:D2}{i:D10}", DateTime.UtcNow));
                    if (i % 5 == 0) await rig.Server.BroadcastScannersAsync();
                }
            })).ToArray();
            await Task.WhenAll(senders);

            var counts = await Task.WhenAll(received);
            T.True(counts.All(c => c == total), "tiap browser harus menerima " + total + ", dapat: " + string.Join(",", counts));
            foreach (var c in clients) c.Dispose();
        });

        await T.Run("port sudah dipakai -> PortInUseException (pesan ramah, bukan crash)", async () =>
        {
            using var first = new Rig();
            var cfg = new ScannerMapConfig();
            cfg.WebSocket.Port = first.Port;
            using var second = new LocalWebSocketServer(new ConfigStore(Path.Combine(T.TempDir(), "m.json"), cfg), () => []);
            await T.Throws<PortInUseException>(() => { second.Start(); return Task.CompletedTask; }, "bind port yang sama");
        });

        await T.Run("Stop memutus browser; Start lagi di port yang sama berfungsi", async () =>
        {
            using var rig = new Rig();
            var ws = await rig.ConnectAsync();
            await ReceiveAsync(ws);

            rig.Server.Stop();
            T.True(!rig.Server.IsRunning, "berhenti");
            T.Eq(0, rig.Server.ConnectedClientCount, "klien dibersihkan");
            ws.Dispose();

            rig.Server.Start();
            using var again = await rig.ConnectAsync();
            T.Eq("hello", (await ReceiveAsync(again)).GetProperty("type").GetString());
        });

        await T.Run("host non-loopback di config ditolak saat Start", async () =>
        {
            var cfg = new ScannerMapConfig();
            cfg.WebSocket.Host = "0.0.0.0";
            cfg.WebSocket.Port = FreePort();
            using var server = new LocalWebSocketServer(new ConfigStore(Path.Combine(T.TempDir(), "m.json"), cfg), () => []);
            await T.Throws<InvalidOperationException>(() => { server.Start(); return Task.CompletedTask; }, "0.0.0.0");
        });

        await T.Run("client yang terhubung lalu diam (tanpa request) tidak menghalangi client lain", async () =>
        {
            using var rig = new Rig();
            using var idle = new TcpClient();
            await idle.ConnectAsync(IPAddress.Loopback, rig.Port); // sengaja tidak kirim apa pun
            using var ws = await rig.ConnectAsync();
            T.Eq("hello", (await ReceiveAsync(ws)).GetProperty("type").GetString());
        });
    }
}
