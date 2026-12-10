// FoldLink -> WacOS: phone events (calls, texts, live activities) over a local named pipe, and WacOS actions back to the
// phone. Protocol: docs/protocol/foldlink.md ("PC -> WacOS").
//
//   \\.\pipe\CustomGalaxy.FoldLink.Events   UTF-8 JSON lines (no BOM, '\n'), max 1 MB per line, several clients.
//
// Security: DACL = current user allow ReadWrite|CreateNewInstance|Synchronize, NETWORK (S-1-5-2) deny, owner = current
// user, no inherited ACEs. The first instance is created with FILE_FLAG_FIRST_PIPE_INSTANCE (PipeOptions.FirstPipeInstance):
// if another process already owns the name we log it and do not serve (no squatting). A listening instance is created
// before a connected one is handed off, so the name is never free while FoldLink runs.
//
// Threading: every public method is thread-safe and never does pipe I/O on the caller's thread (it only enqueues);
// each client has a bounded outgoing queue (drop oldest) drained by its own writer task, so a slow client never blocks.
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace FoldLink;

sealed class PipeHub : IDisposable
{
    public const string DefaultName = "CustomGalaxy.FoldLink.Events";
    public const int QueueSize = 256;              // per client, drop oldest
    public const int MaxLine = 1 << 20;            // 1 MB per line, both directions
    public const int MaxClients = 16;
    public const int MaxReplyChars = 2000;
    public const int MaxId = 256;                  // id / thread / key / ref from WacOS (longer -> error "too-long")
    public const int MaxDisplay = 256;             // activity.pc.update title / text (longer -> truncated)
    static readonly string[] IdFields = { "id", "thread", "key", "ref" };
    const int SmsReplay = 20;
    static readonly TimeSpan SmsReplayAge = TimeSpan.FromMinutes(30);

    /// WacOS -> phone: the only accepted types, each with the fields that are passed on (everything else is dropped).
    static readonly Dictionary<string, string[]> Actions = new()
    {
        ["call.answer"] = new[] { "id" },
        ["call.decline"] = new[] { "id" },
        ["sms.reply"] = new[] { "thread", "text", "ref" },
        ["sms.read"] = new[] { "thread", "ref" },
        ["activity.pc.update"] = new[] { "key", "kind", "title", "text", "endsAt", "remainingMs", "paused", "progress", "indeterminate" },
        ["activity.pc.end"] = new[] { "key" },
    };
    static readonly Dictionary<string, string[]> Required = new()
    {
        ["call.answer"] = new[] { "id" },
        ["call.decline"] = new[] { "id" },
        ["sms.reply"] = new[] { "thread", "text" },
        ["sms.read"] = new[] { "thread" },
        ["activity.pc.update"] = new[] { "key", "kind" },
        ["activity.pc.end"] = new[] { "key" },
    };

    // non-ASCII as raw UTF-8. Escaped: " \ control characters, and characters outside the BMP (emoji arrive as
    // 🙂 surrogate-pair escapes), so clients must decode \u escapes including surrogate pairs.
    static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly string _name;
    readonly Func<JsonObject, Task<bool>> _toPhone;
    readonly Action<string> _log;
    readonly Func<long> _clock;                    // PC epoch ms
    readonly CancellationTokenSource _cts = new();
    readonly object _lock = new();
    readonly List<Client> _clients = new();
    int _nextClient;
    bool _started;

    // state for replay (under _lock)
    string? _phone;
    long? _skew;                                   // phone clock - PC clock, from the last "now"
    sealed class Call { public JsonObject? Incoming; public JsonObject? Active; public long At; }
    readonly Dictionary<string, Call> _calls = new();
    readonly Dictionary<string, (JsonObject msg, long at)> _activities = new();
    readonly Dictionary<string, string> _icons = new();
    readonly List<(JsonObject msg, long at)> _sms = new();

    /// <param name="pipeName">pipe name without \\.\pipe\ (tests use a random one)</param>
    /// <param name="toPhone">sends a message to the phone; false = not connected / failed</param>
    public PipeHub(string pipeName, Func<JsonObject, Task<bool>> toPhone, Action<string> log, Func<long>? clock = null)
    {
        _name = pipeName; _toPhone = toPhone; _log = log;
        _clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    public string Name => _name;
    public int ClientCount { get { lock (_lock) return _clients.Count; } }

    /// Creates the first pipe instance and starts accepting. false = the name is owned by someone else (logged) or failed.
    /// Blocking only briefly (CreateNamedPipe); call it off the UI thread.
    public bool Start()
    {
        if (_started) return true;
        NamedPipeServerStream first;
        try { first = NewInstance(first: true); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            _log($"pipe {_name}: name already in use by another process, not serving ({e.GetType().Name}: {e.Message})");
            return false;
        }
        _started = true;
        _log($"pipe {_name}: serving");
        _ = AcceptLoop(first);
        return true;
    }

    public void Dispose()
    {
        _cts.Cancel();
        Client[] all;
        lock (_lock) { all = _clients.ToArray(); _clients.Clear(); }
        foreach (var c in all) c.Close();
    }

    // ---- pipe security --------------------------------------------------------------------------------------------

    public static PipeSecurity Security()
    {
        var me = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("no user SID");
        var ps = new PipeSecurity();
        ps.SetAccessRuleProtection(true, false);   // no inherited ACEs
        ps.SetOwner(me);
        ps.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return ps;
    }

    NamedPipeServerStream NewInstance(bool first)
    {
        var opts = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        // MaxAllowedServerInstances: a new listener can always be created while others are connected (clients are
        // capped at MaxClients separately), so the name is never released between instances.
        return NamedPipeServerStreamAcl.Create(_name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, opts, 64 * 1024, 64 * 1024, Security(), HandleInheritability.None, 0);
    }

    // ---- accept / per-client I/O ----------------------------------------------------------------------------------

    async Task AcceptLoop(NamedPipeServerStream listener)
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await listener.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { listener.Dispose(); return; }
            catch (Exception e)
            {
                // a client that connected and vanished, etc.: replace this instance (new one first, so the name stays ours)
                _log($"pipe accept: {e.GetType().Name}: {e.Message}");
                var fresh = await NextInstance().ConfigureAwait(false);
                listener.Dispose();
                if (fresh == null) return;
                listener = fresh;
                continue;
            }
            var connected = listener;
            var next = await NextInstance().ConfigureAwait(false);
            Accept(connected);
            if (next == null) return;
            listener = next;
        }
        listener.Dispose();
    }

    async Task<NamedPipeServerStream?> NextInstance()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { return NewInstance(first: false); }
            catch (Exception e)
            {
                _log($"pipe instance: {e.GetType().Name}: {e.Message}");
                try { await Task.Delay(1000, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
        }
        return null;
    }

    void Accept(NamedPipeServerStream pipe)
    {
        int id = Interlocked.Increment(ref _nextClient);
        string who = ClientImage(pipe.SafePipeHandle);
        Client c;
        lock (_lock)
        {
            if (_clients.Count >= MaxClients)
            {
                _log($"pipe client {id} refused (too many clients): {who}");
                pipe.Dispose();
                return;
            }
            // hello + replay, then live: all under the lock so nothing is lost or interleaved
            var lines = new List<byte[]> { Line(new JsonObject { ["t"] = "hello", ["v"] = 1, ["phone"] = _phone }) };
            foreach (var m in ReplayLocked()) lines.Add(Line(m));
            c = new Client(id, pipe, Math.Max(QueueSize, lines.Count + 64));
            foreach (var l in lines) c.Enqueue(l);
            _clients.Add(c);
        }
        _log($"pipe client {id} connected: {who}");
        _ = WriteLoop(c);
        _ = ReadLoop(c);
    }

    void Drop(Client c, string why)
    {
        bool had;
        lock (_lock) had = _clients.Remove(c);
        c.Close();
        if (had) _log($"pipe client {c.Id} disconnected ({why})");
    }

    async Task WriteLoop(Client c)
    {
        string why = "closed";
        try
        {
            await foreach (var line in c.Out.Reader.ReadAllAsync(c.Cts.Token).ConfigureAwait(false))
                await c.Pipe.WriteAsync(line, c.Cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { why = "write: " + e.GetType().Name; }
        Drop(c, why);
    }

    async Task ReadLoop(Client c)
    {
        string why = "closed";
        var buf = new byte[64 * 1024];
        var line = new MemoryStream();
        bool start = true;
        try
        {
            while (true)
            {
                int n = await c.Pipe.ReadAsync(buf, c.Cts.Token).ConfigureAwait(false);
                if (n == 0) break;
                int from = 0;
                if (start && n >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF) from = 3;   // tolerate a BOM
                start = false;
                for (int i = from; i < n; i++)
                {
                    if (buf[i] != (byte)'\n') continue;
                    line.Write(buf, from, i - from);
                    from = i + 1;
                    if (line.Length > MaxLine) { why = "line over 1 MB"; goto done; }
                    var bytes = line.ToArray();
                    line.SetLength(0);
                    await FromClient(c, bytes).ConfigureAwait(false);
                }
                line.Write(buf, from, n - from);
                if (line.Length > MaxLine) { why = "line over 1 MB"; break; }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { why = "read: " + e.GetType().Name; }
        done:
        Drop(c, why);
    }

    // ---- WacOS -> phone -------------------------------------------------------------------------------------------

    async Task FromClient(Client c, byte[] bytes)
    {
        int len = bytes.Length;
        if (len > 0 && bytes[len - 1] == (byte)'\r') len--;
        if (len == 0) return;
        JsonObject? m;
        try { m = JsonNode.Parse(Encoding.UTF8.GetString(bytes, 0, len)) as JsonObject; } catch { m = null; }
        string? t = Str(m, "t");
        if (m == null || t == null || !Actions.TryGetValue(t, out var fields)) return;   // anything else is ignored

        var fwd = new JsonObject { ["t"] = t };
        foreach (var f in fields) if (m[f] is { } v) fwd[f] = v.DeepClone();
        foreach (var f in Required[t])
            if (fwd[f] is not JsonValue) { Reply(c, Error(t, "bad-request"), t == "sms.reply" ? SmsFail(m, "bad-request") : null); return; }
        if (IdFields.Any(f => fwd[f] is { } v && v.GetValueKind() != JsonValueKind.String))
        { Reply(c, Error(t, "bad-request"), t == "sms.reply" ? SmsFail(m, "bad-request") : null); return; }
        bool tooLong = IdFields.Any(f => Str(fwd, f) is { Length: > MaxId })
                       || (t == "sms.reply" && (Str(fwd, "text")?.Length ?? 0) > MaxReplyChars);
        if (tooLong) { Reply(c, Error(t, "too-long"), t == "sms.reply" ? SmsFail(m, "too-long") : null); return; }
        if (t == "activity.pc.update")
        {
            // title/text are display strings: truncated rather than refused
            foreach (var f in new[] { "title", "text" })
                if (Str(fwd, f) is { Length: > MaxDisplay } s) fwd[f] = s[..MaxDisplay];
            ToPhoneClock(fwd);
        }

        bool online; lock (_lock) online = _phone != null;
        bool sent = online && await _toPhone(fwd).ConfigureAwait(false);
        if (!sent) Reply(c, Error(t, "phone-offline"), t == "sms.reply" ? SmsFail(m, "phone-offline") : null);
    }

    /// endsAt is in the PC's clock; the phone renders it with its own. Shift it when the clocks are visibly apart.
    void ToPhoneClock(JsonObject m)
    {
        long? skew; lock (_lock) skew = _skew;
        if (skew is long s && Math.Abs(s) > 2000 && m["endsAt"] is JsonValue v && v.TryGetValue(out long ends))
            m["endsAt"] = ends + s;
    }

    static JsonObject Error(string forType, string reason) => new() { ["t"] = "error", ["for"] = forType, ["reason"] = reason };

    static JsonObject SmsFail(JsonObject m, string reason) => new()
    {
        ["t"] = "sms.result", ["thread"] = Str(m, "thread") ?? "", ["ref"] = Str(m, "ref") ?? "",
        ["action"] = "reply", ["ok"] = false, ["reason"] = reason,
    };

    void Reply(Client c, JsonObject a, JsonObject? b)
    {
        c.Enqueue(Line(a));
        if (b != null) c.Enqueue(Line(b));
    }

    // ---- phone -> WacOS ---------------------------------------------------------------------------------------------

    /// The phone connected (name) or disconnected (null). A connection that replaces another also clears the old state.
    public void OnLink(string? phone)
    {
        lock (_lock)
        {
            long now = _clock();
            foreach (var key in _activities.Keys) BroadcastLocked(new JsonObject { ["t"] = "activity.end", ["key"] = key });
            foreach (var id in _calls.Keys)
            {
                var ended = new JsonObject { ["t"] = "call.ended", ["id"] = id, ["missed"] = false };
                if (_skew is long s) ended["now"] = now + s;
                BroadcastLocked(ended);
            }
            _activities.Clear(); _icons.Clear(); _calls.Clear(); _sms.Clear();
            if (phone == null) _skew = null;
            _phone = phone;
            BroadcastLocked(new JsonObject { ["t"] = "link", ["phone"] = phone });
        }
    }

    /// A phone message of prefix call./sms./activity.: update the replay state and forward it verbatim.
    public void FromPhone(JsonObject m)
    {
        string? t = Str(m, "t");
        if (t == null) return;
        lock (_lock)
        {
            long at = _clock();
            if (m["now"] is JsonValue nv && nv.TryGetValue(out long phoneNow)) _skew = phoneNow - at;
            switch (t)
            {
                case "call.incoming" when Str(m, "id") is { } id:
                {
                    var call = _calls.TryGetValue(id, out var c0) ? c0 : _calls[id] = new Call();
                    var copy = (JsonObject)m.DeepClone();
                    if (copy["photo"] == null && call.Incoming?["photo"] is { } photo) copy["photo"] = photo.DeepClone();
                    call.Incoming = copy; call.At = at;
                    break;
                }
                case "call.active" when Str(m, "id") is { } id:
                {
                    var call = _calls.TryGetValue(id, out var c0) ? c0 : _calls[id] = new Call();
                    call.Active = (JsonObject)m.DeepClone(); call.At = at;
                    break;
                }
                case "call.ended" when Str(m, "id") is { } id:
                    _calls.Remove(id);
                    break;
                case "sms.message":
                    _sms.Add(((JsonObject)m.DeepClone(), at));
                    if (_sms.Count > 100) _sms.RemoveRange(0, _sms.Count - 100);
                    break;
                case "sms.cleared" when Str(m, "thread") is { } thread:
                    _sms.RemoveAll(x => Str(x.msg, "thread") == thread);
                    break;
                case "activity.update" when Str(m, "key") is { } key:
                {
                    var copy = (JsonObject)m.DeepClone();
                    if (copy["icon"] is JsonValue iv && iv.TryGetValue(out string? icon)) _icons[key] = icon;
                    copy.Remove("icon");
                    _activities[key] = (copy, at);
                    break;
                }
                case "activity.end" when Str(m, "key") is { } key:
                    _activities.Remove(key); _icons.Remove(key);
                    break;
            }
            BroadcastLocked(m);
        }
    }

    /// Current state as messages: open calls, live activities (with icon), recent uncleared texts. "now" is moved
    /// forward by the time since it arrived, so a client's skew estimate stays right.
    List<JsonObject> ReplayLocked()
    {
        long pcNow = _clock();
        var list = new List<JsonObject>();
        JsonObject Aged(JsonObject m, long at)
        {
            var c = (JsonObject)m.DeepClone();
            if (c["now"] is JsonValue v && v.TryGetValue(out long n)) c["now"] = n + (pcNow - at);
            return c;
        }
        foreach (var call in _calls.Values.OrderBy(c => c.At))
        {
            if (call.Active != null)
            {
                var a = Aged(call.Active, call.At);
                // replay extra: who it is (WacOS may not have seen the call.incoming)
                if (call.Incoming?["name"] is { } name) a["name"] = name.DeepClone();
                if (call.Incoming?["number"] is { } number) a["number"] = number.DeepClone();
                list.Add(a);
            }
            else if (call.Incoming != null) list.Add(Aged(call.Incoming, call.At));
        }
        foreach (var (key, (msg, at)) in _activities.OrderBy(x => x.Value.at))
        {
            var a = Aged(msg, at);
            if (_icons.TryGetValue(key, out var icon)) a["icon"] = icon;
            list.Add(a);
        }
        var since = pcNow - (long)SmsReplayAge.TotalMilliseconds;
        foreach (var (msg, _) in _sms.Where(x => x.at >= since).TakeLast(SmsReplay)) list.Add((JsonObject)msg.DeepClone());
        foreach (var m in list) m["replay"] = true;   // WacOS shows replayed state silently (no sound / banner burst)
        return list;
    }

    void BroadcastLocked(JsonObject m)
    {
        if (_clients.Count == 0) return;
        var line = Line(m);
        foreach (var c in _clients) c.Enqueue(line);
    }

    static byte[] Line(JsonObject m)
    {
        var s = m.ToJsonString(Json);
        var b = new byte[Encoding.UTF8.GetByteCount(s) + 1];
        Encoding.UTF8.GetBytes(s, 0, s.Length, b, 0);
        b[^1] = (byte)'\n';
        return b;
    }

    static string? Str(JsonObject? m, string k) =>
        m?[k] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    // ---- client ---------------------------------------------------------------------------------------------------

    sealed class Client
    {
        public readonly int Id;
        public readonly NamedPipeServerStream Pipe;
        public readonly Channel<byte[]> Out;
        public readonly CancellationTokenSource Cts = new();
        int _closed;

        public Client(int id, NamedPipeServerStream pipe, int capacity)
        {
            Id = id; Pipe = pipe;
            Out = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(capacity)
            { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        }

        public void Enqueue(byte[] line) => Out.Writer.TryWrite(line);

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            Out.Writer.TryComplete();
            try { Cts.Cancel(); } catch { }
            try { Pipe.Dispose(); } catch { }
        }
    }

    // ---- who connected (log only) -----------------------------------------------------------------------------------

    static string ClientImage(SafePipeHandle h)
    {
        if (!GetNamedPipeClientProcessId(h, out uint pid)) return "pid ?";
        var p = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (p == IntPtr.Zero) return $"pid {pid}";
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(p, 0, sb, ref size) ? $"{sb} (pid {pid})" : $"pid {pid}";
        }
        finally { CloseHandle(p); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);
}
