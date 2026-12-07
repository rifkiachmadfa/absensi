using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ScannerBridge.Logging;
using ScannerBridge.Mapping;

namespace ScannerBridge.Networking;

/// <summary>Satu scanner di mata browser (dikirim dalam pesan "hello").</summary>
public sealed record ScannerAnnounce(string Id, string Name, bool Online);

/// <summary>Satu hasil scan yang disiarkan ke browser.</summary>
public sealed record ScanBroadcast(string ScannerId, string ScannerName, string Text, DateTime TimestampUtc);

/// <summary>Port sudah dipakai proses lain (biasanya Scanner Bridge kedua, atau bridge versi lama yang masih berjalan).</summary>
public sealed class PortInUseException : Exception
{
    public int Port { get; }

    public PortInUseException(int port, Exception inner)
        : base($"Port {port} sedang dipakai aplikasi lain.", inner)
    {
        Port = port;
    }
}

/// <summary>
/// Server WebSocket LOKAL (loopback saja) yang menyiarkan hasil scan ke tab
/// browser di PC yang sama. Protokol TIDAK berubah dari versi sebelumnya
/// (hello / scan / ping, auth token opsional) sehingga scannerServiceClient
/// di sisi Next.js tetap berfungsi tanpa perubahan. Tambahan yang kompatibel:
/// pesan "hello" sekarang membawa field "online" per scanner, dan dikirim
/// ulang setiap kali daftar/status scanner berubah.
///
/// PERUBAHAN PENTING dari versi HttpListener:
///
/// 1. TIDAK BUTUH ADMIN. HttpListener di Windows bisa menolak bind dengan
///    "Access is denied" dan operator harus menjalankan `netsh http add
///    urlacl` sebagai Administrator -- mustahil dibebankan ke guru. Server
///    ini memakai TcpListener di 127.0.0.1 yang selalu boleh untuk user
///    biasa, lalu menangani handshake WebSocket (RFC 6455) sendiri dan
///    menyerahkan framing ke WebSocket.CreateFromStream bawaan .NET.
///
/// 2. PEMERIKSAAN ORIGIN. Server yang hanya bind ke loopback tetap bisa
///    dijangkau JavaScript dari halaman web MANA PUN yang sedang dibuka di
///    PC ini. Sebelumnya tidak ada pemeriksaan, sehingga situs asing bisa
///    ikut membaca isi scan. Sekarang browser harus datang dari Origin yang
///    ada di allowedOrigins; selain itu ditolak (403) dan dilaporkan lewat
///    <see cref="OriginBlocked"/> supaya UI bisa menawarkan "Izinkan".
///    Klien tanpa header Origin (alat lokal non-browser) tetap diterima;
///    token opsional adalah pertahanan untuk kasus itu.
///
/// 3. Header Host divalidasi (anti DNS-rebinding) dan semua kiriman per
///    client diserialisasi dengan lock -- WebSocket.SendAsync tidak boleh
///    dipanggil bersamaan, dan sebelumnya ping/scan bisa bertabrakan.
///
/// Server ini hanya MENGANTAR teks QR mentah. Validasi, duplikat, status
/// HADIR/TERLAMBAT, dan penyimpanan tetap 100% di AttendanceService server
/// Next.js -- bridge tidak menduplikasi logic absensi apa pun.
/// </summary>
public sealed class LocalWebSocketServer : IDisposable
{
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const int MaxHeaderBytes = 8192;
    private const int MaxConnections = 32;

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AuthTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan OriginNotifyThrottle = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private sealed record HttpRequest(string Method, string Target, Dictionary<string, string> Headers)
    {
        public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
    }

    private sealed class Client
    {
        public Guid Id { get; } = Guid.NewGuid();
        public WebSocket Socket { get; }
        public SemaphoreSlim SendLock { get; } = new(1, 1);

        public Client(WebSocket socket) => Socket = socket;
    }

    private readonly ConfigStore _store;
    private readonly Func<IReadOnlyList<ScannerAnnounce>> _scannersProvider;
    private readonly ConcurrentDictionary<Guid, Client> _clients = new();
    private readonly ConcurrentDictionary<string, DateTime> _originNotified = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private Task? _pingTask;
    private int _activeConnections;
    private int _port;
    private bool _disposed;

    public LocalWebSocketServer(ConfigStore store, Func<IReadOnlyList<ScannerAnnounce>> scannersProvider)
    {
        _store = store;
        _scannersProvider = scannersProvider;
    }

    public bool IsRunning => _listener is not null;
    public int Port => _port;
    public int ConnectedClientCount => _clients.Count;

    /// <summary>Jumlah browser tersambung berubah. Dipanggil dari thread pool.</summary>
    public event Action<int>? ClientCountChanged;

    /// <summary>Ada browser dari situs yang BELUM diizinkan mencoba menyambung. Argumen: origin ternormalisasi.</summary>
    public event Action<string>? OriginBlocked;

    // ------------------------------------------------------------------ lifecycle

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRunning) return;

        var cfg = _store.Current.WebSocket;
        var host = string.IsNullOrWhiteSpace(cfg.Host) ? "127.0.0.1" : cfg.Host;

        if (host is not ("127.0.0.1" or "localhost"))
        {
            // Jangan pernah mengekspos data absensi mentah ke jaringan sekolah
            // (Bagian 27 spesifikasi utama): host non-loopback ditolak eksplisit.
            throw new InvalidOperationException(
                $"websocket.host harus \"127.0.0.1\" atau \"localhost\" (loopback saja), bukan \"{host}\".");
        }

        var listener = new TcpListener(IPAddress.Loopback, cfg.Port);
        if (OperatingSystem.IsWindows())
        {
            // Cegah proses lain ikut bind port yang sama (hijack).
            listener.ExclusiveAddressUse = true;
        }

        try
        {
            listener.Start(16);
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
        {
            throw new PortInUseException(cfg.Port, ex);
        }

        _port = cfg.Port;
        _listener = listener;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _acceptTask = Task.Run(() => AcceptLoopAsync(listener, ct));
        _pingTask = Task.Run(() => PingLoopAsync(ct));

        if (string.IsNullOrWhiteSpace(cfg.Token))
        {
            Log.Debug("Token WebSocket kosong -- pertahanan utama: loopback + daftar situs yang diizinkan.");
        }

        Log.Info($"Server lokal aktif di 127.0.0.1:{_port} (hanya bisa diakses dari PC ini).");
    }

    public void Stop()
    {
        var listener = _listener;
        if (listener is null) return;

        _listener = null;
        try { _cts?.Cancel(); } catch { /* sudah disposed */ }
        try { listener.Stop(); } catch { /* sudah berhenti */ }

        foreach (var (id, client) in _clients)
        {
            if (_clients.TryRemove(id, out _))
            {
                try { client.Socket.Abort(); } catch { /* abaikan */ }
            }
        }

        try { Task.WaitAll([_acceptTask ?? Task.CompletedTask, _pingTask ?? Task.CompletedTask], 1500); }
        catch { /* task dibatalkan -- normal */ }

        _cts?.Dispose();
        _cts = null;
        RaiseClientCount();
        Log.Info("Server lokal berhenti.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
    }

    // ------------------------------------------------------------------ broadcast

    public Task BroadcastScanAsync(ScanBroadcast scan) => BroadcastAsync(new
    {
        type = "scan",
        scannerId = scan.ScannerId,
        scannerName = scan.ScannerName,
        text = scan.Text,
        timestampUtc = scan.TimestampUtc.ToString("o"),
    });

    /// <summary>Kirim ulang daftar + status scanner ("hello") ke semua browser. Client lama menganggapnya pembaruan daftar.</summary>
    public Task BroadcastScannersAsync() => BroadcastAsync(HelloPayload());

    private object HelloPayload() => new
    {
        type = "hello",
        scanners = _scannersProvider()
            .Select(s => new { id = s.Id, name = s.Name, online = s.Online })
            .ToList(),
    };

    private Task BroadcastAsync(object payload)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        var tasks = _clients.Values.Select(c => SendAsync(c, bytes)).ToArray();
        return tasks.Length == 0 ? Task.CompletedTask : Task.WhenAll(tasks);
    }

    /// <summary>Kirim satu pesan ke satu client, terserialisasi. Tidak pernah melempar; client yang gagal dibuang.</summary>
    private async Task<bool> SendAsync(Client client, byte[] bytes)
    {
        var cts = _cts;
        if (cts is null) return false;

        try
        {
            await client.SendLock.WaitAsync(cts.Token).ConfigureAwait(false);
            try
            {
                if (client.Socket.State != WebSocketState.Open) return false;

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                timeout.CancelAfter(SendTimeout);
                await client.Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, timeout.Token)
                    .ConfigureAwait(false);
                return true;
            }
            finally
            {
                client.SendLock.Release();
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Gagal kirim ke satu browser (kemungkinan baru terputus): {ex.Message}");
            if (_clients.TryRemove(client.Id, out _))
            {
                try { client.Socket.Abort(); } catch { /* abaikan */ }
                RaiseClientCount();
            }
            return false;
        }
    }

    private async Task PingLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(PingInterval, ct).ConfigureAwait(false);
                if (_clients.IsEmpty) continue;
                await BroadcastAsync(new { type = "ping" }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // server dimatikan -- normal
        }
    }

    // ------------------------------------------------------------------ connections

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try
            {
                tcp = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Error($"Gagal menerima koneksi masuk: {ex.Message}");
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                continue;
            }

            if (Interlocked.Increment(ref _activeConnections) > MaxConnections)
            {
                Interlocked.Decrement(ref _activeConnections);
                tcp.Dispose();
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleConnectionAsync(tcp, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Debug($"Koneksi berakhir dengan error: {ex.Message}");
                }
                finally
                {
                    Interlocked.Decrement(ref _activeConnections);
                }
            }, CancellationToken.None);
        }
    }

    private async Task HandleConnectionAsync(TcpClient tcp, CancellationToken ct)
    {
        using var _ = tcp;
        tcp.NoDelay = true;

        // Ekstra-defensif: walau listener hanya bind ke loopback.
        if (tcp.Client.RemoteEndPoint is not IPEndPoint remote || !IPAddress.IsLoopback(remote.Address))
        {
            return;
        }

        var stream = tcp.GetStream();

        HttpRequest? request;
        using (var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            handshakeCts.CancelAfter(HandshakeTimeout);
            try
            {
                request = await ReadRequestAsync(stream, handshakeCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
            {
                return; // client tidak mengirim request lengkap tepat waktu
            }
        }

        if (request is null)
        {
            await WriteResponseAsync(stream, 400, "Bad Request", "Permintaan tidak valid.").ConfigureAwait(false);
            return;
        }

        if (request.Method != "GET")
        {
            await WriteResponseAsync(stream, 405, "Method Not Allowed", "Gunakan GET.").ConfigureAwait(false);
            return;
        }

        if (!IsHostAllowed(request.Header("Host")))
        {
            // Anti DNS-rebinding: nama host selain 127.0.0.1/localhost ditolak.
            await WriteResponseAsync(stream, 403, "Forbidden", "Host tidak diizinkan.").ConfigureAwait(false);
            return;
        }

        if (!IsWebSocketUpgrade(request))
        {
            // Halaman cek manual: operator bisa buka http://127.0.0.1:8765 di browser.
            // Sengaja tanpa header CORS dan tanpa data apa pun -- hanya penanda "hidup".
            if (request.Target is "/" or "/health")
            {
                await WriteResponseAsync(stream, 200, "OK", "Scanner Bridge aktif.").ConfigureAwait(false);
            }
            else
            {
                await WriteResponseAsync(stream, 404, "Not Found", "Tidak ditemukan.").ConfigureAwait(false);
            }
            return;
        }

        if (request.Header("Sec-WebSocket-Version") != "13")
        {
            await WriteResponseAsync(stream, 426, "Upgrade Required", "Gunakan WebSocket versi 13.",
                "Sec-WebSocket-Version: 13").ConfigureAwait(false);
            return;
        }

        var key = request.Header("Sec-WebSocket-Key");
        if (!IsValidWebSocketKey(key))
        {
            await WriteResponseAsync(stream, 400, "Bad Request", "Sec-WebSocket-Key tidak valid.").ConfigureAwait(false);
            return;
        }

        var originHeader = request.Header("Origin");
        if (originHeader is not null)
        {
            var origin = ConfigStore.NormalizeOrigin(originHeader);
            if (origin is null || !_store.IsOriginAllowed(origin))
            {
                await WriteResponseAsync(stream, 403, "Forbidden", "Situs ini belum diizinkan.").ConfigureAwait(false);
                NotifyOriginBlocked(origin ?? originHeader);
                return;
            }
        }

        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + WebSocketGuid)));
        var handshake =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        var handshakeBytes = Encoding.ASCII.GetBytes(handshake);
        await stream.WriteAsync(handshakeBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
        {
            IsServer = true,
            SubProtocol = null,
            KeepAliveInterval = TimeSpan.FromSeconds(30),
        });

        await RunClientAsync(socket, ct).ConfigureAwait(false);
    }

    private async Task RunClientAsync(WebSocket socket, CancellationToken ct)
    {
        var client = new Client(socket);
        var expectedToken = _store.Current.WebSocket.Token;

        try
        {
            if (!string.IsNullOrEmpty(expectedToken))
            {
                var authed = await TryAuthenticateAsync(socket, expectedToken, ct).ConfigureAwait(false);
                if (!authed)
                {
                    Log.Warn("Browser ditolak: token tidak cocok / tidak dikirim.");
                    await CloseQuietlyAsync(socket, WebSocketCloseStatus.PolicyViolation, "Token tidak valid").ConfigureAwait(false);
                    return;
                }
            }

            _clients[client.Id] = client;
            Log.Info($"Browser tersambung ({_clients.Count} aktif).");
            RaiseClientCount();

            await SendAsync(client, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(HelloPayload(), JsonOptions)))
                .ConfigureAwait(false);

            // Satu arah (scanner -> browser). Loop ini hanya untuk mendeteksi close.
            var buffer = new byte[1024];
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or SocketException)
        {
            // tab ditutup / laptop sleep / server berhenti -- normal
        }
        finally
        {
            if (_clients.TryRemove(client.Id, out _))
            {
                Log.Info($"Browser terputus ({_clients.Count} aktif).");
                RaiseClientCount();
            }
            await CloseQuietlyAsync(socket, WebSocketCloseStatus.NormalClosure, "bye").ConfigureAwait(false);
        }
    }

    private static async Task<bool> TryAuthenticateAsync(WebSocket socket, string expectedToken, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(AuthTimeout);

        try
        {
            var buffer = new byte[4096];
            var result = await socket.ReceiveAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (result.MessageType != WebSocketMessageType.Text || !result.EndOfMessage) return false;

            using var doc = JsonDocument.Parse(buffer.AsMemory(0, result.Count));
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "auth") return false;
            if (!root.TryGetProperty("token", out var token)) return false;

            var provided = Encoding.UTF8.GetBytes(token.GetString() ?? "");
            var expected = Encoding.UTF8.GetBytes(expectedToken);
            return provided.Length == expected.Length && CryptographicOperations.FixedTimeEquals(provided, expected);
        }
        catch
        {
            return false; // parse gagal / timeout = auth gagal, bukan crash
        }
    }

    // ------------------------------------------------------------------ HTTP helpers

    private bool IsHostAllowed(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var h = host.Trim().ToLowerInvariant();
        return h == $"127.0.0.1:{_port}" || h == $"localhost:{_port}" || h == $"[::1]:{_port}";
    }

    private static bool IsWebSocketUpgrade(HttpRequest request)
    {
        var upgrade = request.Header("Upgrade");
        var connection = request.Header("Connection");
        if (upgrade is null || connection is null) return false;

        return upgrade.Trim().Equals("websocket", StringComparison.OrdinalIgnoreCase)
               && connection.Split(',').Any(t => t.Trim().Equals("upgrade", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsValidWebSocketKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        try
        {
            return Convert.FromBase64String(key.Trim()).Length == 16;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Baca header HTTP BYTE DEMI BYTE sampai CRLFCRLF -- sengaja tidak
    /// membaca lebih dari yang dibutuhkan supaya tidak ada byte WebSocket
    /// yang ikut "termakan" buffer header sebelum stream diserahkan ke
    /// WebSocket.CreateFromStream. Request lokal kecil; biaya per-byte tak berarti.
    /// </summary>
    private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var bytes = new byte[MaxHeaderBytes];
        var one = new byte[1];
        var length = 0;
        var complete = false;

        while (length < MaxHeaderBytes)
        {
            var read = await stream.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (read == 0) return null;

            bytes[length++] = one[0];
            if (length >= 4
                && bytes[length - 4] == '\r' && bytes[length - 3] == '\n'
                && bytes[length - 2] == '\r' && bytes[length - 1] == '\n')
            {
                complete = true;
                break;
            }
        }

        if (!complete) return null;

        var text = Encoding.Latin1.GetString(bytes, 0, length);
        var lines = text.Split("\r\n", StringSplitOptions.None);
        var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length != 3 || !requestLine[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0) break;

            var colon = line.IndexOf(':');
            if (colon <= 0) return null;

            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            headers[name] = headers.TryGetValue(name, out var existing) ? $"{existing}, {value}" : value;
        }

        return new HttpRequest(requestLine[0], requestLine[1], headers);
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream, int status, string reason, string body, string? extraHeader = null)
    {
        try
        {
            var bodyBytes = Encoding.UTF8.GetBytes(body);
            var head =
                $"HTTP/1.1 {status} {reason}\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                $"Content-Length: {bodyBytes.Length}\r\n" +
                "Connection: close\r\n" +
                (extraHeader is null ? "" : extraHeader + "\r\n") +
                "\r\n";

            var headBytes = Encoding.ASCII.GetBytes(head);
            using var timeout = new CancellationTokenSource(SendTimeout);
            await stream.WriteAsync(headBytes, timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(bodyBytes, timeout.Token).ConfigureAwait(false);
            await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            // client sudah pergi -- tidak ada yang perlu dilakukan
        }
    }

    private static async Task CloseQuietlyAsync(WebSocket socket, WebSocketCloseStatus status, string description)
    {
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.CloseOutputAsync(status, description, timeout.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // socket sudah tidak bisa ditutup rapi -- aman diabaikan
        }
    }

    private void NotifyOriginBlocked(string origin)
    {
        var now = DateTime.UtcNow;
        if (_originNotified.TryGetValue(origin, out var last) && now - last < OriginNotifyThrottle) return;
        _originNotified[origin] = now;

        Log.Warn($"Situs belum diizinkan mencoba menyambung: {origin}");
        try
        {
            OriginBlocked?.Invoke(origin);
        }
        catch (Exception ex)
        {
            Log.Error($"Handler OriginBlocked gagal: {ex.Message}");
        }
    }

    private void RaiseClientCount()
    {
        try
        {
            ClientCountChanged?.Invoke(_clients.Count);
        }
        catch (Exception ex)
        {
            Log.Error($"Handler ClientCountChanged gagal: {ex.Message}");
        }
    }
}
