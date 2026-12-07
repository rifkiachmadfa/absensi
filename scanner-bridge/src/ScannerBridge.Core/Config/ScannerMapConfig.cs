using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScannerBridge.Mapping;

public sealed class ScannerEntry
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("devicePath")]
    public string DevicePath { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary>
    /// OPSIONAL, override PER SCANNER dari
    /// <see cref="ScannerMapConfig.DefaultCompletionTimeoutMs"/>. Diperlukan
    /// karena unit yang lebih jauh dari PC (Bluetooth Classic HID, bukan
    /// USB) punya jeda antar-keystroke yang lebih besar -- kalau default
    /// global (80ms) dipakai untuk unit itu, satu barcode bisa terpecah
    /// jadi beberapa event scan. Null berarti pakai default global.
    /// </summary>
    [JsonPropertyName("completionTimeoutMs")]
    public int? CompletionTimeoutMs { get; set; }

    /// <summary>
    /// OPSIONAL, override PER SCANNER dari
    /// <see cref="ScannerMapConfig.DefaultExpectedTokenLength"/>. Kalau
    /// diisi, buffer scanner ini di-flush SEGERA saat mencapai panjang ini.
    /// </summary>
    [JsonPropertyName("expectedTokenLength")]
    public int? ExpectedTokenLength { get; set; }

    /// <summary>
    /// BARU: alamat Bluetooth scanner ("AA:BB:CC:DD:EE:FF"), diisi otomatis
    /// kalau scanner dipasangkan lewat aplikasi ini. Dipakai untuk membaca
    /// status koneksi Bluetooth (terhubung / terputus). Null untuk scanner
    /// USB atau scanner hasil mapping lama -- status mereka hanya berdasar
    /// keberadaan device HID di Windows.
    /// </summary>
    [JsonPropertyName("bluetoothAddress")]
    public string? BluetoothAddress { get; set; }

    /// <summary>BARU: nama perangkat Bluetooth asli (mis. "EP5300BT") -- hanya info untuk operator.</summary>
    [JsonPropertyName("bluetoothName")]
    public string? BluetoothName { get; set; }
}

public sealed class WebSocketConfig
{
    [JsonPropertyName("host")]
    public string Host { get; set; } = "127.0.0.1";

    [JsonPropertyName("port")]
    public int Port { get; set; } = 8765;

    /// <summary>
    /// Token pairing OPSIONAL. Kalau diisi, browser (lewat
    /// scannerServiceClient) wajib mengirim token yang sama sebagai pesan
    /// pertama sebelum menerima siaran scan apa pun. BUKAN credential
    /// Supabase -- murni token lokal. Kosongkan untuk menonaktifkan.
    /// </summary>
    [JsonPropertyName("token")]
    public string Token { get; set; } = "";
}

public sealed class ScannerMapConfig
{
    public const int MinPort = 1024;
    public const int MaxPort = 65535;

    [JsonPropertyName("websocket")]
    public WebSocketConfig WebSocket { get; set; } = new();

    [JsonPropertyName("scanners")]
    public List<ScannerEntry> Scanners { get; set; } = [];

    /// <summary>
    /// BARU: daftar situs web (Origin) yang boleh menyambung ke WebSocket
    /// lokal ini, mis. "https://absensi.sekolah.sch.id". Tanpa ini, halaman
    /// web MANA PUN yang dibuka di browser PC ini bisa menyambung ke
    /// ws://127.0.0.1 dan ikut membaca isi scan. Situs baru muncul sebagai
    /// permintaan di UI dan baru masuk daftar ini setelah operator menekan
    /// "Izinkan".
    /// </summary>
    [JsonPropertyName("allowedOrigins")]
    public List<string> AllowedOrigins { get; set; } = [];

    /// <summary>
    /// BARU: alamat halaman Absensi yang dibuka tombol "Buka halaman Absensi"
    /// (mis. "https://absensi.sekolah.sch.id/absensi/scanner-fisik"). Origin-nya
    /// otomatis ikut masuk <see cref="AllowedOrigins"/> saat diisi lewat
    /// Pengaturan, jadi operator tidak perlu menunggu kotak "Izinkan".
    /// </summary>
    [JsonPropertyName("webAppUrl")]
    public string? WebAppUrl { get; set; }

    /// <summary>BARU: buka <see cref="WebAppUrl"/> di browser otomatis setiap Scanner Bridge dimulai.</summary>
    [JsonPropertyName("openWebAppOnStart")]
    public bool OpenWebAppOnStart { get; set; }

    /// <summary>
    /// Jeda diam (ms) default yang dianggap "satu scan selesai" untuk
    /// scanner yang TIDAK mengisi "completionTimeoutMs" sendiri.
    /// </summary>
    [JsonPropertyName("defaultCompletionTimeoutMs")]
    public int DefaultCompletionTimeoutMs { get; set; } = 80;

    /// <summary>
    /// Panjang token QR yang diharapkan (karakter) untuk flush segera.
    /// Format qrToken proyek absensi saat ini SELALU `STD-XXXXXXXXXXXX`
    /// (16 karakter). Null menonaktifkan fitur ini.
    /// </summary>
    [JsonPropertyName("defaultExpectedTokenLength")]
    public int? DefaultExpectedTokenLength { get; set; }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Salinan dalam (deep copy) -- dasar copy-on-write di <see cref="ConfigStore"/>.</summary>
    public ScannerMapConfig Clone()
    {
        var json = JsonSerializer.Serialize(this, JsonOptions);
        return JsonSerializer.Deserialize<ScannerMapConfig>(json, JsonOptions) ?? new ScannerMapConfig();
    }

    /// <summary>Rapikan nilai hasil baca file supaya kode lain tidak perlu defensif terhadap null/di luar rentang.</summary>
    public ScannerMapConfig Normalize()
    {
        WebSocket ??= new WebSocketConfig();
        Scanners ??= [];
        AllowedOrigins ??= [];
        WebSocket.Host = string.IsNullOrWhiteSpace(WebSocket.Host) ? "127.0.0.1" : WebSocket.Host.Trim();
        WebSocket.Token ??= "";
        if (WebSocket.Port is < MinPort or > MaxPort) WebSocket.Port = 8765;
        if (DefaultCompletionTimeoutMs <= 0) DefaultCompletionTimeoutMs = 80;
        WebAppUrl = ConfigStore.NormalizeWebAppUrl(WebAppUrl); // nilai tulisan tangan yang tidak valid dibuang
        return this;
    }

    /// <summary>
    /// Baca file config. File tidak ada -> config kosong. File ada tapi
    /// rusak -> dipindah ke "*.corrupt-yyyyMMddHHmmss" (TIDAK dihapus, supaya
    /// mapping lama masih bisa dipulihkan manual) dan config kosong dipakai.
    /// </summary>
    public static ScannerMapConfig LoadOrDefault(string path)
    {
        if (!File.Exists(path)) return new ScannerMapConfig();

        try
        {
            var json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<ScannerMapConfig>(json, JsonOptions);
            return (parsed ?? new ScannerMapConfig()).Normalize();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Logging.Log.Error($"scanner-map.json tidak bisa dibaca ({ex.Message}).");
            try
            {
                var backup = $"{path}.corrupt-{DateTime.Now:yyyyMMddHHmmss}";
                File.Move(path, backup);
                Logging.Log.Warn($"File rusak dipindah ke: {backup}");
            }
            catch
            {
                // tidak bisa dipindah -- biarkan, Save() berikutnya akan menimpanya
            }
            return new ScannerMapConfig();
        }
    }

    /// <summary>Tulis atomik: file sementara lalu rename, supaya listrik mati di tengah tulis tidak merusak config.</summary>
    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(this, JsonOptions);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }
}
