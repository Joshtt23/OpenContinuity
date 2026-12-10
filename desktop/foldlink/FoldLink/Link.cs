// The PC end of the Fold link (ADR-0006): a TLS WebSocket on the LAN that the Companion app connects to.
//
// Trust model
//   * The PC has a self-signed certificate (Identity). The phone learns its SHA-256 fingerprint from the pairing QR
//     code and accepts no other certificate, so nobody on the Wi-Fi can impersonate the PC.
//   * Pairing: the QR code also carries a one-time token (5 minutes). A phone that presents it gets a random 256-bit
//     device key; only the key's SHA-256 is stored here. Later connections present the key.
//   * Everything after "hello" is JSON messages: {"t":"status",...}, {"t":"ring"}, ... (one type per feature).
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FoldLink;

static class Paths
{
    // settable only by the headless test harness (tests/foldlink-camera), which points it at a temp folder
    public static string Dir { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CustomGalaxy", "FoldLink");
    public static string File(string name) { Directory.CreateDirectory(Dir); return Path.Combine(Dir, name); }
    public static void Log(string msg)
    {
        try { System.IO.File.AppendAllText(File("foldlink.log"), $"{DateTime.Now:s} {msg}{Environment.NewLine}"); } catch { }
    }
}

/// The PC's certificate, created once and kept DPAPI-encrypted (current user) in identity.bin.
static class Identity
{
    public static X509Certificate2 Load()
    {
        string path = Paths.File("identity.bin");
        if (System.IO.File.Exists(path))
        {
            try
            {
                byte[] pfx = ProtectedData.Unprotect(System.IO.File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
                return new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
            }
            catch (Exception e) { Paths.Log("identity unreadable, making a new one (phones must pair again): " + e.Message); }
        }
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN=FoldLink {Environment.MachineName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
        byte[] bytes = cert.Export(X509ContentType.Pfx);
        System.IO.File.WriteAllBytes(path, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
        Paths.Log("created identity");
        // SChannel can't use an ephemeral key: reload from the PFX
        return new X509Certificate2(bytes, (string?)null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }

    public static string Fingerprint(X509Certificate2 c) => Convert.ToHexString(SHA256.HashData(c.RawData)).ToLowerInvariant();
}

/// Paired phones: name + SHA-256 of their device key (devices.json). The keys themselves never touch the disk here.
sealed class DeviceStore
{
    public sealed record Device(string Name, string KeyHash, DateTime Paired);
    readonly string _path = Paths.File("devices.json");
    List<Device> _list;

    public DeviceStore()
    {
        try { _list = JsonSerializer.Deserialize<List<Device>>(System.IO.File.ReadAllText(_path)) ?? new(); }
        catch { _list = new(); }
    }

    public int Count { get { lock (this) return _list.Count; } }

    public string Add(string name)
    {
        string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        lock (this) { _list.Add(new Device(name, Hash(key), DateTime.Now)); Save(); }
        return key;
    }

    public Device? Find(string key)
    {
        byte[] h = Convert.FromHexString(Hash(key));
        lock (this) return _list.FirstOrDefault(d => CryptographicOperations.FixedTimeEquals(Convert.FromHexString(d.KeyHash), h));
    }

    public void Clear() { lock (this) { _list.Clear(); Save(); } }

    void Save() => System.IO.File.WriteAllText(_path, JsonSerializer.Serialize(_list, new JsonSerializerOptions { WriteIndented = true }));
    static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}

/// The server. One phone at a time (a newer connection replaces the older one).
sealed class LinkServer
{
    internal static int Port = 47821;                      // the test harness uses another port on loopback
    internal static IPAddress BindAddress = IPAddress.Any;
    public readonly X509Certificate2 Cert = Identity.Load();
    public readonly DeviceStore Devices = new();
    public string Fingerprint => Identity.Fingerprint(Cert);

    public event Action<string?>? Connected;              // phone name, or null on disconnect
    public event Action<JsonObject>? Message;              // everything after hello
    public event Action<byte[]>? Binary;                   // binary frames after hello (photos, files)

    WebSocket? _phone;
    string? _token; DateTime _tokenExpires;
    readonly SemaphoreSlim _send = new(1, 1);

    public string? PhoneName { get; private set; }
    /// [panel] Where the connected phone came from (shown in the control panel's link line); null when not connected.
    public IPAddress? PhoneAddress { get; private set; }

    /// A new one-time pairing token (valid 5 minutes), and the link the QR code carries.
    public string NewPairingLink()
    {
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _tokenExpires = DateTime.UtcNow.AddMinutes(5);
        string hosts = string.Join(",", LanAddresses());
        string pc = Uri.EscapeDataString(Environment.MachineName);
        return $"cgfold://pair?h={hosts}&p={Port}&fp={Fingerprint}&t={_token}&n={pc}";
    }

    public void CancelPairing() => _token = null;

    public async Task StartAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k => k.Listen(BindAddress, Port, l => l.UseHttps(Cert)));
        var app = b.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
        app.Map("/link", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await Session(ws, ctx.Connection.RemoteIpAddress);
        });
        await app.StartAsync();
        Paths.Log($"listening on {Port}, fingerprint {Fingerprint}");
    }

    async Task Session(WebSocket ws, IPAddress? from)
    {
        var hello = await Receive(ws);
        if (hello?["t"]?.GetValue<string>() != "hello") return;
        string name = hello["device"]?.GetValue<string>() ?? "Phone";
        string? key = hello["key"]?.GetValue<string>();
        string? token = hello["token"]?.GetValue<string>();
        string? newKey = null;

        if (key != null && Devices.Find(key) is { } dev) name = dev.Name;
        else if (token != null && _token != null && DateTime.UtcNow < _tokenExpires &&
                 CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(_token)))
        {
            _token = null;                                   // one use
            newKey = Devices.Add(name);
            Paths.Log($"paired {name} from {from}");
        }
        else
        {
            Paths.Log($"refused {name} from {from} (unknown key or expired token)");
            await SendTo(ws, new JsonObject { ["t"] = "denied" });
            await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "not paired", default);
            return;
        }

        var welcome = new JsonObject { ["t"] = "welcome", ["pc"] = Environment.MachineName };
        if (newKey != null) welcome["key"] = newKey;
        await SendTo(ws, welcome);

        var old = Interlocked.Exchange(ref _phone, ws);
        if (old != null) try { old.Abort(); } catch { }
        PhoneName = name;
        PhoneAddress = from;
        Paths.Log($"connected {name} from {from}");
        Connected?.Invoke(name);
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var (m, bin) = await ReceiveAny(ws);
                if (m == null && bin == null) break;
                if (m != null) Message?.Invoke(m); else Binary?.Invoke(bin!);
            }
        }
        catch (Exception e) { Paths.Log("session ended: " + e.Message); }
        finally
        {
            if (Interlocked.CompareExchange(ref _phone, null, ws) == ws)
            {
                PhoneName = null;
                PhoneAddress = null;
                Paths.Log($"disconnected {name}");
                Connected?.Invoke(null);
            }
        }
    }

    public async Task<bool> Send(JsonObject msg)
    {
        var ws = _phone;
        if (ws == null || ws.State != WebSocketState.Open) return false;
        try { await SendTo(ws, msg); return true; } catch { return false; }
    }

    public async Task<bool> SendBinary(byte[] data)
    {
        var ws = _phone;
        if (ws == null || ws.State != WebSocketState.Open) return false;
        await _send.WaitAsync();
        try { await ws.SendAsync(data, WebSocketMessageType.Binary, true, default); return true; }
        catch { return false; }
        finally { _send.Release(); }
    }

    async Task SendTo(WebSocket ws, JsonObject msg)
    {
        byte[] data = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _send.WaitAsync();
        try { await ws.SendAsync(data, WebSocketMessageType.Text, true, default); }
        finally { _send.Release(); }
    }

    static async Task<JsonObject?> Receive(WebSocket ws) => (await ReceiveAny(ws)).json;

    /// One message: JSON text (up to 1 MB) or a binary frame (up to 64 MB). (null, null) = closed or invalid.
    static async Task<(JsonObject? json, byte[]? bin)> ReceiveAny(WebSocket ws)
    {
        var buf = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, default);
            if (r.MessageType == WebSocketMessageType.Close) return (null, null);
            ms.Write(buf, 0, r.Count);
            if (ms.Length > (r.MessageType == WebSocketMessageType.Binary ? 64 << 20 : 1 << 20)) return (null, null);
            if (r.EndOfMessage)
            {
                if (r.MessageType == WebSocketMessageType.Binary) return (null, ms.ToArray());
                break;
            }
        }
        try { return (JsonNode.Parse(ms.ToArray()) as JsonObject, null); } catch { return (null, null); }
    }

    /// IPv4 addresses the phone can try, best first: interfaces that are up and have a default gateway.
    public static IEnumerable<string> LanAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => (n, p: n.GetIPProperties()))
            .OrderByDescending(x => x.p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
            .ThenBy(x => x.n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || x.n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase))
            .SelectMany(x => x.p.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address.ToString()))
            .Where(a => !a.StartsWith("169.254."))
            .Distinct()
            .Take(4);
}
