// Fold Display (DisplayFeature.cs): what FoldLink needs from the local Apollo (Sunshine fork, ClassicOldSong/Apollo
// 0.4.6) and from Windows. Source-code verified against Apollo v0.4.6 (research/continuity/fold-display-toggle-2026-12-03.md):
//   * ApolloConfig: the host's uniqueid (sunshine_state.json root.uniqueid), its name (sunshine_name, else the computer
//     name), the "Desktop" app's uuid (apps.json), the web UI port (port + 1, default 47990) and the TLS certificate
//     its web UI serves (credentials/cacert.pem, the same one as GameStream; config key "cert"). All user-readable.
//     sunshine_state.json also holds the web UI's username/password hash: it is parsed with the rest of the file,
//     but only root.uniqueid is used, and nothing from it is logged.
//   * ApolloWeb: the web UI API on 127.0.0.1, TLS pinned to exactly that certificate (no "accept any"), and only
//     while the port's listener is ApolloService's own process (or its child): Apollo's installer leaves the private
//     key cakey.pem readable by every user, so the pin alone would not stop a local squatter. Auth is
//     Apollo's cookie login (POST /api/login {username,password} -> Set-Cookie auth=...), not HTTP Basic; then
//     POST /api/apps/close (Content-Type application/json) ends the running app and with it the stream. Apollo keeps
//     ONE web session: a login here signs a browser out of the web UI (and the other way round; we log in again).
//   * ApolloLogin: the web UI credentials from %LOCALAPPDATA%\CustomGalaxy\secrets\apollo-web.bin (DPAPI CurrentUser,
//     UTF-8 JSON {"user":"...","password":"..."}), written by scripts\set-secret.ps1 apollo-web. Never logged.
//   * VirtualMonitor: is the Virtual Display Driver monitor part of the desktop (the session hook
//     desktop\second-display\fold-display-mode.ps1 attaches it at session start and detaches it at the end).
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FoldLink;

sealed record ApolloInfo(string HostUuid, string HostName, string? AppUuid, string AppName, int WebPort, string CertPath);

static class ApolloConfig
{
    public const string DefaultDir = @"C:\Program Files\Apollo\config";
    public const string AppName = "Desktop";

    /// Reads the Apollo config folder. Throws (with a message fit for the log) when something essential is missing.
    public static ApolloInfo Read(string dir = DefaultDir)
    {
        var conf = ParseConf(Path.Combine(dir, "sunshine.conf"));
        string Resolve(string key, string fallback)
        {
            string p = conf.TryGetValue(key, out var v) && v.Length > 0 ? v : fallback;
            return Path.IsPathRooted(p) ? p : Path.Combine(dir, p);
        }

        var state = JsonNode.Parse(File.ReadAllText(Resolve("file_state", "sunshine_state.json")))?.AsObject()
                    ?? throw new InvalidDataException("sunshine_state.json is empty");
        string uuid = state["root"]?["uniqueid"] is JsonValue u && u.TryGetValue(out string? s) && Guid.TryParse(s, out _) ? s
                      : throw new InvalidDataException("no root.uniqueid in sunshine_state.json (start Apollo once)");

        string? appUuid = null; string appName = AppName;
        string appsPath = Resolve("file_apps", "apps.json");
        if (File.Exists(appsPath) && JsonNode.Parse(File.ReadAllText(appsPath))?["apps"] is JsonArray apps)
        {
            var app = apps.OfType<JsonObject>().FirstOrDefault(a => string.Equals(Str(a, "name"), AppName, StringComparison.OrdinalIgnoreCase));
            if (app != null)
            {
                appName = Str(app, "name")!;
                appUuid = Str(app, "uuid") is { } au && Guid.TryParse(au, out _) ? au : null;
            }
        }

        int port = conf.TryGetValue("port", out var ps) && int.TryParse(ps, out int p) && p > 0 && p < 65535 ? p : 47989;
        string name = conf.TryGetValue("sunshine_name", out var n) && n.Length > 0 ? n : Environment.MachineName;
        return new ApolloInfo(uuid, name, appUuid, appName, port + 1, Resolve("cert", Path.Combine("credentials", "cacert.pem")));
    }

    /// sunshine.conf: "key = value" lines, '#' comments.
    public static Dictionary<string, string> ParseConf(string path)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return d;
        foreach (var raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            d[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return d;
    }

    static string? Str(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null;
}

/// The Apollo web UI login (never logged, never shown).
sealed class ApolloLogin
{
    public required string User { get; init; }
    public required string Password { get; init; }
    public const string SecretName = "apollo-web";

    /// {"user":"...","password":"..."} ("username" is accepted too). null when malformed.
    public static ApolloLogin? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            string? user = Get(o, "user") ?? Get(o, "username");
            string? pass = Get(o, "password");
            return user != null && pass != null ? new ApolloLogin { User = user, Password = pass } : null;
        }
        catch (JsonException) { return null; }
    }

    static string? Get(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null;
    public override string ToString() => "ApolloLogin(***)";
}

/// %LOCALAPPDATA%\CustomGalaxy\secrets\<name>.bin, DPAPI CurrentUser, UTF-8 inside (scripts\set-secret.ps1).
static class Secrets
{
    /// settable only by the self-test
    public static string Dir { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CustomGalaxy", "secrets");

    /// null when the secret was never stored. Throws CryptographicException when it can't be decrypted.
    public static string? Read(string name)
    {
        string path = Path.Combine(Dir, name + ".bin");
        if (!File.Exists(path)) return null;
        byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}

enum ApolloResult { Ok, NoSecret, BadSecret, LoginFailed, CertMismatch, NotApollo, Unreachable, Error }

/// Apollo's web UI API on this PC. TLS is accepted only when the server's certificate is byte-for-byte the pinned one.
sealed class ApolloWeb : IDisposable
{
    readonly HttpClient _http;
    readonly CookieContainer _cookies = new();
    readonly Uri _base;
    readonly Func<bool> _isApollo;
    readonly int _port;
    bool _loggedIn;
    volatile bool _pinRejected;
    public string Key { get; }

    /// [isApollo]: is the listener on [port] really Apollo (default: ApolloProcess.Owns); checked before every call.
    public ApolloWeb(int port, X509Certificate2 pinned, Func<bool>? isApollo = null)
    {
        byte[] pin = pinned.RawData;
        _port = port;
        _isApollo = isApollo ?? (() => ApolloProcess.Owns(port));
        Key = port + "|" + Convert.ToHexString(SHA256.HashData(pin));
        _base = new Uri($"https://127.0.0.1:{port}/");
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = true,
            CookieContainer = _cookies,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            SslOptions =
            {
                TargetHost = "localhost",
                // The pin replaces chain and name checks (the cert is self-signed and names no host).
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    bool ok = cert != null && CryptographicOperations.FixedTimeEquals(cert.GetRawCertData(), pin);
                    if (!ok) _pinRejected = true;
                    return ok;
                },
            },
        };
        _http = new HttpClient(handler) { BaseAddress = _base, Timeout = TimeSpan.FromSeconds(8) };
    }

    /// Loads the pinned certificate from Apollo's PEM file (public certificate only).
    public static X509Certificate2 LoadCert(string pemPath) => X509Certificate2.CreateFromPem(File.ReadAllText(pemPath));

    /// Ends the running app (and with it every stream). Logs in first, and again once if the session expired.
    public async Task<ApolloResult> CloseApp(ApolloLogin login)
    {
        try
        {
            if (!_isApollo())
            {
                Paths.Log($"display: port {_port} is not served by ApolloService's process: login not sent");
                return ApolloResult.NotApollo;
            }
            _pinRejected = false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!_loggedIn)
                {
                    var r = await Login(login);
                    if (r != ApolloResult.Ok) return r;
                }
                using var req = new HttpRequestMessage(HttpMethod.Post, "api/apps/close") { Content = Json(new JsonObject()) };
                using var resp = await _http.SendAsync(req);
                if (resp.StatusCode == HttpStatusCode.Unauthorized) { _loggedIn = false; continue; }   // signed out by a browser login
                if (!resp.IsSuccessStatusCode) { Paths.Log($"display: apollo close -> {(int)resp.StatusCode}"); return ApolloResult.Error; }
                var body = JsonNode.Parse(await resp.Content.ReadAsStringAsync()) as JsonObject;
                bool ok = body?["status"] is JsonValue v && v.TryGetValue(out bool b) && b;
                if (!ok) Paths.Log("display: apollo close answered status false");
                return ok ? ApolloResult.Ok : ApolloResult.Error;
            }
            return ApolloResult.LoginFailed;
        }
        catch (Exception e) { return Classify(e); }
    }

    async Task<ApolloResult> Login(ApolloLogin login)
    {
        var o = new JsonObject { ["username"] = login.User, ["password"] = login.Password };
        using var req = new HttpRequestMessage(HttpMethod.Post, "api/login") { Content = Json(o) };
        using var resp = await _http.SendAsync(req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { Paths.Log("display: apollo login refused (check the apollo-web secret)"); return ApolloResult.LoginFailed; }
        if (!resp.IsSuccessStatusCode) { Paths.Log($"display: apollo login -> {(int)resp.StatusCode}"); return ApolloResult.Error; }
        _loggedIn = _cookies.GetCookies(_base)["auth"] != null;
        if (!_loggedIn) Paths.Log("display: apollo login gave no session cookie");
        return _loggedIn ? ApolloResult.Ok : ApolloResult.Error;
    }

    static StringContent Json(JsonObject o)
    {
        var c = new StringContent(o.ToJsonString(), Encoding.UTF8);
        c.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return c;
    }

    ApolloResult Classify(Exception e)
    {
        if (_pinRejected) { Paths.Log("display: apollo TLS certificate did not match the pinned cacert.pem"); return ApolloResult.CertMismatch; }
        for (var x = e; x != null; x = x.InnerException)
            if (x is AuthenticationException) { Paths.Log("display: apollo TLS handshake failed: " + x.Message); return ApolloResult.Error; }
        for (var x = e; x != null; x = x.InnerException)
            if (x is System.Net.Sockets.SocketException || x is TaskCanceledException) { Paths.Log("display: apollo web UI unreachable: " + x.GetType().Name); return ApolloResult.Unreachable; }
        Paths.Log("display: apollo request failed: " + e.GetType().Name);
        return ApolloResult.Error;
    }

    public void Dispose() => _http.Dispose();
}

/// Who listens on Apollo's web port: ApolloService's process, or a process it started (sunshine.exe runs in the
/// user's session as a child of the service). A normal user's process can't be either. Read-only, no admin needed
/// (listener table, service status, Toolhelp snapshot: no process handles are opened).
static class ApolloProcess
{
    public const string Service = "ApolloService";

    public static bool Owns(int port)
    {
        int listener = ListenerPid(port), service = ServicePid(Service);
        if (listener <= 0 || service <= 0) return false;
        return listener == service || ParentPid(listener) == service;
    }

    // ---- TCP listener table (IPv4; Apollo binds 0.0.0.0 by default) ----
    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);
    const int AF_INET = 2, TCP_TABLE_OWNER_PID_LISTENER = 3;

    /// PID listening on 0.0.0.0:port or 127.0.0.1:port, else 0.
    public static int ListenerPid(int port)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
        for (int tries = 0; tries < 3; tries++)
        {
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                uint r = GetExtendedTcpTable(buf, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
                if (r == 122) continue;   // ERROR_INSUFFICIENT_BUFFER: the table grew
                if (r != 0) return 0;
                int n = Marshal.ReadInt32(buf);
                for (int i = 0; i < n; i++)
                {
                    IntPtr row = buf + 4 + i * 24;   // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, pid
                    uint addr = (uint)Marshal.ReadInt32(row, 4);
                    int p = (Marshal.ReadByte(row, 8) << 8) | Marshal.ReadByte(row, 9);   // network byte order
                    if (p == port && (addr == 0 || addr == 0x0100007F)) return Marshal.ReadInt32(row, 20);
                }
                return 0;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return 0;
    }

    // ---- service PID ----
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenSCManager(string? machine, string? db, int access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenService(IntPtr scm, string name, int access);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool QueryServiceStatusEx(IntPtr svc, int level, byte[] buf, int size, out int needed);
    [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr h);

    /// The running service's PID, else 0.
    public static int ServicePid(string name)
    {
        IntPtr scm = OpenSCManager(null, null, 0x0001 /* SC_MANAGER_CONNECT */);
        if (scm == IntPtr.Zero) return 0;
        try
        {
            IntPtr svc = OpenService(scm, name, 0x0004 /* SERVICE_QUERY_STATUS */);
            if (svc == IntPtr.Zero) return 0;
            try
            {
                var b = new byte[36];   // SERVICE_STATUS_PROCESS
                if (!QueryServiceStatusEx(svc, 0 /* SC_STATUS_PROCESS_INFO */, b, b.Length, out _)) return 0;
                return BitConverter.ToInt32(b, 4) == 4 /* SERVICE_RUNNING */ ? BitConverter.ToInt32(b, 28) : 0;
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    // ---- parent PID (Toolhelp snapshot) ----
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public int dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public int th32ModuleID, cntThreads, th32ParentProcessID, pcPriClassBase, dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(int flags, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    public static int ParentPid(int pid)
    {
        IntPtr snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return 0;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = Marshal.SizeOf<PROCESSENTRY32W>(), szExeFile = "" };
            for (bool more = Process32FirstW(snap, ref e); more; more = Process32NextW(snap, ref e))
                if (e.th32ProcessID == pid) return e.th32ParentProcessID;
            return 0;
        }
        finally { CloseHandle(snap); }
    }
}

/// The Virtual Display Driver monitor ("VDD by MTT"): attached to the desktop or not. Read-only.
static class VirtualMonitor
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string? dev, int i, ref DISPLAY_DEVICE dd, int flags);
    const int AttachedToDesktop = 0x1;

    /// Same match as fold-display-mode.ps1: a monitor whose name has "VDD" or whose id has "MTT", on an adapter
    /// output that is part of the desktop.
    public static bool Attached()
    {
        var a = New();
        for (int i = 0; EnumDisplayDevices(null, i, ref a, 0); i++, a = New())
        {
            if ((a.StateFlags & AttachedToDesktop) == 0) continue;
            var m = New();
            for (int j = 0; EnumDisplayDevices(a.DeviceName, j, ref m, 0); j++, m = New())
                if ((m.DeviceString ?? "").Contains("VDD", StringComparison.OrdinalIgnoreCase) || (m.DeviceID ?? "").Contains("MTT", StringComparison.OrdinalIgnoreCase))
                    return true;
        }
        return false;
    }

    static DISPLAY_DEVICE New() { var d = new DISPLAY_DEVICE(); d.cb = Marshal.SizeOf(d); return d; }
}
