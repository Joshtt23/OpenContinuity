// FoldLink.exe --pipe-selftest: exercises PipeHub on a random pipe name (never the real one), without the tray, the
// single-instance mutex, Kestrel, the identity or the log file. Prints PASS/FAIL lines; exit code 0 = all passed.
// From PowerShell (FoldLink is a GUI exe, so pipe it to make PowerShell wait):
//   .\FoldLink.exe --pipe-selftest | Out-String; $LASTEXITCODE
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace FoldLink;

static class PipeSelfTest
{
    static int _fail, _pass;

    public static int Run()
    {
        if (!Console.IsOutputRedirected) AttachConsole(-1);
        try { RunAsync().GetAwaiter().GetResult(); }
        catch (Exception e) { Fail("unexpected: " + e); }
        Console.WriteLine($"{(_fail == 0 ? "ALL PASSED" : "FAILED")}: {_pass} passed, {_fail} failed");
        Console.Out.Flush();
        return _fail == 0 ? 0 : 1;
    }

    static void Check(bool ok, string what)
    {
        if (ok) { _pass++; Console.WriteLine("PASS " + what); }
        else Fail(what);
    }

    static void Fail(string what) { _fail++; Console.WriteLine("FAIL " + what); }

    static async Task RunAsync()
    {
        string name = "CustomGalaxy.FoldLink.SelfTest." + Guid.NewGuid().ToString("N");
        Console.WriteLine("pipe " + name);
        long clock = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool online = true;
        var toPhone = new ConcurrentQueue<JsonObject>();
        var log = new ConcurrentQueue<string>();
        using var hub = new PipeHub(name, m => { if (online) toPhone.Enqueue(m); return Task.FromResult(online); },
                                    s => log.Enqueue(s), () => Interlocked.Read(ref clock));

        // ---- start, DACL, squatting -----------------------------------------------------------------------------
        Check(hub.Start(), "hub starts on a fresh name");
        using (var second = new PipeHub(name, _ => Task.FromResult(false), s => log.Enqueue(s)))
            Check(!second.Start(), "second hub on the same name is refused (FirstPipeInstance)");
        try
        {
            using var raw = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.FirstPipeInstance, 0, 0, PipeHub.Security());
            Fail("raw FirstPipeInstance server on a taken name should fail");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { Check(true, $"raw FirstPipeInstance server refused ({e.GetType().Name})"); }

        using (var probe = new NamedPipeClientStream(".", name, PipeDirection.InOut))
        {
            probe.Connect(3000);
            var sd = probe.GetAccessControl();
            var me = WindowsIdentity.GetCurrent().User!;
            var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
            var rules = sd.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
            foreach (var r in rules) Console.WriteLine($"     ACE {r.AccessControlType} {r.IdentityReference} {r.PipeAccessRights} inherited={r.IsInherited}");
            Console.WriteLine("     owner " + sd.GetOwner(typeof(SecurityIdentifier)));
            var need = PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize;
            Check(rules.Any(r => r.AccessControlType == AccessControlType.Allow && me.Equals(r.IdentityReference) && (r.PipeAccessRights & need) == need),
                  "DACL: current user allowed ReadWrite|CreateNewInstance|Synchronize");
            Check(rules.Any(r => r.AccessControlType == AccessControlType.Deny && network.Equals(r.IdentityReference) && r.PipeAccessRights == PipeAccessRights.FullControl),
                  "DACL: NETWORK (S-1-5-2) denied FullControl");
            Check(rules.Where(r => r.AccessControlType == AccessControlType.Allow).All(r => me.Equals(r.IdentityReference)),
                  "DACL: nobody else allowed");
            Check(rules.All(r => !r.IsInherited), "DACL: no inherited ACEs");
            Check(me.Equals(sd.GetOwner(typeof(SecurityIdentifier))), "owner = current user");
        }

        // ---- state before any client: hello + replay ------------------------------------------------------------
        hub.OnLink("Test Fold");
        long phoneSkew = 10_000;   // phone clock 10 s ahead
        long P() => Interlocked.Read(ref clock) + phoneSkew;
        hub.FromPhone(J($$"""{"t":"sms.message","thread":"old","app":"Messages","pkg":"p","title":"Old","group":false,"from":"Old","text":"old","ts":1,"canReply":true,"canMarkRead":true}"""));
        Interlocked.Add(ref clock, 31 * 60_000);   // older than 30 min from now on
        hub.FromPhone(J($$"""{"t":"call.incoming","id":"c1","number":"+15550100","emergency":false,"waiting":false,"canAnswer":true,"canDecline":true,"photo":"UEhPVE8=","now":{{P()}}}"""));
        hub.FromPhone(J($$"""{"t":"call.incoming","id":"c1","name":"Ada","number":"+15550100","label":"Mobile","emergency":false,"waiting":false,"canAnswer":true,"canDecline":true,"now":{{P()}}}"""));
        hub.FromPhone(J($$"""{"t":"activity.update","key":"a1","pkg":"x","app":"Clock","title":"Timer","icon":"SUNPTg==","ongoing":true,"promoted":true,"chrono":{"base":{{P() + 60000}},"countDown":true},"now":{{P()}}}"""));
        hub.FromPhone(J($$"""{"t":"activity.update","key":"a1","pkg":"x","app":"Clock","title":"Timer 2","ongoing":true,"promoted":true,"now":{{P()}}}"""));
        hub.FromPhone(J($$"""{"t":"activity.update","key":"a2","pkg":"y","app":"Maps","title":"Gone","ongoing":true,"promoted":false,"now":{{P()}}}"""));
        hub.FromPhone(J("""{"t":"activity.end","key":"a2"}"""));
        for (int i = 0; i < 25; i++)
            hub.FromPhone(J($$"""{"t":"sms.message","thread":"{{(i == 3 ? "gone" : "t1")}}","app":"Messages","pkg":"p","title":"Bob","group":false,"from":"Bob","text":"m{{i}} é🙂","ts":{{i}},"canReply":true,"canMarkRead":true}"""));
        hub.FromPhone(J("""{"t":"sms.cleared","thread":"gone"}"""));
        Interlocked.Add(ref clock, 5000);          // replayed "now" must move forward by this

        using var a = await TestClient.Open(name, read: true);
        var hello = await a.Next();
        Check(hello?["t"]?.ToString() == "hello" && hello["v"]?.GetValue<int>() == 1 && hello["phone"]?.ToString() == "Test Fold", "hello {v:1, phone}");
        Check(!a.SawBom, "no UTF-8 BOM");
        var replay = await a.Drain();
        var call = replay.FirstOrDefault(m => T(m) == "call.incoming");
        Check(call?["name"]?.ToString() == "Ada" && call["photo"]?.ToString() == "UEhPVE8=", "replay: ringing call (latest info, photo kept)");
        Check(call?["now"]?.GetValue<long>() == P(), "replay: call 'now' aged to the current phone time");
        var acts = replay.Where(m => T(m) == "activity.update").ToList();
        Check(acts.Count == 1 && acts[0]["title"]?.ToString() == "Timer 2" && acts[0]["icon"]?.ToString() == "SUNPTg==", "replay: live activity (latest, icon re-attached, ended one absent)");
        var sms = replay.Where(m => T(m) == "sms.message").ToList();
        Check(sms.Count == 20 && sms.All(m => m["thread"]?.ToString() == "t1") && sms[^1]["text"]?.ToString() == "m24 é🙂",
              $"replay: last 20 texts, cleared and >30 min old excluded (got {sms.Count})");
        Check(replay.Count == 22, $"replay: nothing else (got {replay.Count})");
        Check(replay.All(m => m["replay"] is JsonValue rv && rv.GetValue<bool>()), "replay: every replayed line has replay:true");
        Check(hello!["replay"] == null, "hello has no replay flag");
        Check(a.RawUtf8, "non-ASCII (BMP) sent as raw UTF-8; emoji round-trip via \\u surrogate pairs");

        // ---- live forwarding ------------------------------------------------------------------------------------
        var live = J($$"""{"t":"activity.pc.action","key":"wacos.timer","action":"cancel"}""");
        hub.FromPhone(live);
        Check(JsonNode.DeepEquals(await a.Next(), live), "phone message forwarded verbatim");
        var res = J("""{"t":"sms.result","thread":"t1","ref":"","action":"read","ok":true}""");
        hub.FromPhone(res);
        Check(JsonNode.DeepEquals(await a.Next(), res), "sms.result for sms.read (ref \"\") forwarded");

        // ---- actions WacOS -> phone ------------------------------------------------------------------------------
        a.Send("""{"t":"ring"}""");
        a.Send("""{"t":"status","battery":1}""");
        a.Send("not json");
        a.Send("""{"t":"call.answer","id":"c1","evil":"x"}""");
        a.Send("""{"t":"sms.read","thread":"t1","ref":"r0"}""");
        a.Send($$"""{"t":"activity.pc.update","key":"wacos.timer","kind":"timer","title":"Tea","endsAt":1000000}""");
        await WaitFor(() => toPhone.Count >= 3, 3000);
        await Task.Delay(300);
        var sent = toPhone.ToArray(); toPhone.Clear();
        Check(sent.Length == 3 && T(sent[0]) == "call.answer" && T(sent[1]) == "sms.read" && T(sent[2]) == "activity.pc.update",
              $"only allowed actions forwarded, in order (got {string.Join(",", sent.Select(T))})");
        Check(sent.Length > 0 && sent[0].Count == 2 && sent[0]["id"]?.ToString() == "c1", "unknown fields stripped");
        Check(sent.Length > 2 && sent[2]["endsAt"]?.GetValue<long>() == 1000000 + phoneSkew, "timer endsAt shifted to the phone clock");
        a.Send($$"""{"t":"sms.reply","thread":"t1","ref":"r1","text":"{{new string('x', 2001)}}"}""");
        var tl = await a.Next(); var tl2 = await a.Next();
        Check(T(tl) == "error" && tl?["reason"]?.ToString() == "too-long" && T(tl2) == "sms.result" && tl2?["ok"]?.GetValue<bool>() == false,
              "sms.reply over 2000 chars refused");
        a.Send("""{"t":"call.decline"}""");
        var br = await a.Next();
        Check(T(br) == "error" && br?["for"]?.ToString() == "call.decline" && br["reason"]?.ToString() == "bad-request", "missing id -> bad-request");
        string longId = new('i', PipeHub.MaxId + 1);
        a.Send($$"""{"t":"call.answer","id":"{{longId}}"}""");
        var li = await a.Next();
        Check(T(li) == "error" && li?["for"]?.ToString() == "call.answer" && li["reason"]?.ToString() == "too-long", "id over 256 chars -> too-long");
        a.Send($$"""{"t":"sms.reply","thread":"t1","ref":"{{longId}}","text":"hi"}""");
        var lr = await a.Next(); var lr2 = await a.Next();
        Check(T(lr) == "error" && lr?["reason"]?.ToString() == "too-long" && T(lr2) == "sms.result" && lr2?["ok"]?.GetValue<bool>() == false,
              "sms.reply ref over 256 chars -> too-long + sms.result ok:false");
        a.Send("""{"t":"activity.pc.end","key":42}""");
        var nk = await a.Next();
        Check(T(nk) == "error" && nk?["reason"]?.ToString() == "bad-request", "non-string key -> bad-request");
        Check(toPhone.IsEmpty, "refused actions not sent to the phone");
        a.Send($$"""{"t":"activity.pc.update","key":"wacos.copy","kind":"progress","title":"{{new string('T', 300)}}","text":"{{new string('x', 300)}}","progress":5}""");
        await WaitFor(() => !toPhone.IsEmpty, 3000);
        toPhone.TryDequeue(out var trunc);
        Check(trunc?["title"]?.ToString().Length == PipeHub.MaxDisplay && trunc["text"]?.ToString().Length == PipeHub.MaxDisplay,
              "activity.pc.update title/text truncated to 256");

        // ---- phone goes offline -----------------------------------------------------------------------------------
        online = false;
        hub.OnLink(null);
        var off = new List<JsonObject?> { await a.Next(), await a.Next(), await a.Next() };
        Check(off.Any(m => T(m) == "activity.end" && m?["key"]?.ToString() == "a1"), "offline: activity.end for each live activity");
        Check(off.Any(m => T(m) == "call.ended" && m?["id"]?.ToString() == "c1" && m["missed"]?.GetValue<bool>() == false), "offline: call.ended{missed:false} for the open call");
        Check(T(off[^1]) == "link" && off[^1]!["phone"] == null, "offline: link{phone:null}");
        a.Send("""{"t":"sms.reply","thread":"t1","ref":"r2","text":"hi"}""");
        var e1 = await a.Next(); var e2 = await a.Next();
        Check(T(e1) == "error" && e1?["for"]?.ToString() == "sms.reply" && e1["reason"]?.ToString() == "phone-offline", "offline: error{for, reason:phone-offline}");
        Check(T(e2) == "sms.result" && e2?["ref"]?.ToString() == "r2" && e2["thread"]?.ToString() == "t1" && e2["ok"]?.GetValue<bool>() == false && e2["action"]?.ToString() == "reply",
              "offline: sms.result ok:false with the reply's ref");
        a.Send("""{"t":"call.answer","id":"c1"}""");
        var e3 = await a.Next();
        Check(T(e3) == "error" && e3?["for"]?.ToString() == "call.answer", "offline: call.answer -> error");
        Check(toPhone.IsEmpty, "offline: nothing sent to the phone");
        using (var b = await TestClient.Open(name, read: true))
        {
            var h = await b.Next(); var rest = await b.Drain();
            Check(T(h) == "hello" && h!["phone"] == null && rest.Count == 0, "after offline: hello{phone:null} and empty replay");
        }
        online = true;
        hub.OnLink("Test Fold");
        Check(T(await a.Next()) == "link", "online again: link{phone}");

        // ---- slow client never blocks -------------------------------------------------------------------------------
        using var slow = await TestClient.Open(name, read: false);
        await WaitFor(() => hub.ClientCount == 2, 3000);
        string pad = new('z', 2000);
        const int N = 5000;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < N; i++)
            hub.FromPhone(J($$"""{"t":"activity.update","key":"k","pkg":"x","app":"A","title":"{{i}}","text":"{{pad}}","ongoing":true,"promoted":false}"""));
        hub.FromPhone(J("""{"t":"activity.end","key":"MARK"}"""));
        sw.Stop();
        Check(sw.ElapsedMilliseconds < 2000, $"{N} x 2 KB broadcast to a non-reading client took {sw.ElapsedMilliseconds} ms");
        bool fastGotMark = await a.Until(m => T(m) == "activity.end" && m?["key"]?.ToString() == "MARK", 10000);
        Check(fastGotMark, "a reading client still gets everything up to the last message");
        slow.StartReading();
        bool slowGotMark = await slow.Until(m => T(m) == "activity.end" && m?["key"]?.ToString() == "MARK", 10000);
        Check(slowGotMark && slow.Received < N, $"slow client: oldest dropped, newest kept ({slow.Received} of {N + 2} lines)");

        // ---- line cap --------------------------------------------------------------------------------------------
        using (var big = await TestClient.Open(name, read: true))
        {
            await big.Next(); await big.Drain();
            big.SendRaw(Encoding.UTF8.GetBytes(new string('x', PipeHub.MaxLine + 10)));
            Check(await big.Closed(5000), "a line over 1 MB disconnects that client");
        }
        Check(hub.ClientCount >= 1 && await Ping(hub, a), "other clients unaffected");

        foreach (var l in log) Console.WriteLine("     log: " + l);
    }

    static async Task<bool> Ping(PipeHub hub, TestClient c)
    {
        hub.FromPhone(J("""{"t":"call.result","id":"x","action":"answer","ok":false,"reason":"no-call"}"""));
        return await c.Until(m => T(m) == "call.result", 3000);
    }

    static JsonObject J(string s) => (JsonObject)JsonNode.Parse(s)!;
    static string? T(JsonNode? m) => m?["t"]?.ToString();

    static async Task WaitFor(Func<bool> cond, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < ms) await Task.Delay(20);
    }

    [DllImport("kernel32.dll")]
    static extern bool AttachConsole(int pid);

    /// A WacOS stand-in: raw byte reader (to see BOMs and UTF-8), JSON lines out.
    sealed class TestClient : IDisposable
    {
        readonly NamedPipeClientStream _p;
        readonly Channel<JsonObject?> _in = Channel.CreateUnbounded<JsonObject?>();
        readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool SawBom, RawUtf8;
        public int Received;

        TestClient(NamedPipeClientStream p) { _p = p; }

        public static async Task<TestClient> Open(string name, bool read)
        {
            var p = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await p.ConnectAsync(3000);
            var c = new TestClient(p);
            if (read) c.StartReading();
            return c;
        }

        public void StartReading() => _ = Task.Run(ReadLoop);

        async Task ReadLoop()
        {
            var buf = new byte[64 * 1024]; var line = new MemoryStream(); bool first = true;
            try
            {
                while (true)
                {
                    int n = await _p.ReadAsync(buf);
                    if (n == 0) break;
                    if (first && n >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF) SawBom = true;
                    first = false;
                    for (int i = 0; i < n; i++)
                    {
                        if (buf[i] != (byte)'\n') { line.WriteByte(buf[i]); continue; }
                        var bytes = line.ToArray(); line.SetLength(0);
                        if (Encoding.UTF8.GetString(bytes).Contains("é")) RawUtf8 = true;
                        Received++;
                        JsonObject? m; try { m = JsonNode.Parse(bytes) as JsonObject; } catch { m = null; }
                        _in.Writer.TryWrite(m);
                    }
                }
            }
            catch { }
            _closed.TrySetResult();
        }

        public async Task<JsonObject?> Next(int ms = 3000)
        {
            using var cts = new CancellationTokenSource(ms);
            try { return await _in.Reader.ReadAsync(cts.Token); } catch { return null; }
        }

        /// Everything that arrives until 400 ms of silence.
        public async Task<List<JsonObject>> Drain()
        {
            var list = new List<JsonObject>();
            while (await Next(400) is { } m) list.Add(m);
            return list;
        }

        public async Task<bool> Until(Func<JsonObject?, bool> pred, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                var m = await Next((int)Math.Max(1, ms - sw.ElapsedMilliseconds));
                if (m != null && pred(m)) return true;
            }
            return false;
        }

        public async Task<bool> Closed(int ms) => await Task.WhenAny(_closed.Task, Task.Delay(ms)) == _closed.Task;

        public void Send(string json) => SendRaw(Encoding.UTF8.GetBytes(json + "\n"));

        public void SendRaw(byte[] b)
        {
            try { _p.Write(b); _p.Flush(); } catch { }
        }

        public void Dispose() { try { _p.Dispose(); } catch { } }
    }
}
