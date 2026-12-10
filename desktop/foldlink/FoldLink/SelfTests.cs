// Headless self-tests for items #15/H (no network, no server port, no mutex: safe while FoldLink is running).
//   FoldLink.exe --selftest-transfer   frames, flow window, file names, and LOOPBACK transfers of a large temp file
//                                      between two engines (hash, duplicate names, cancel, corruption, link loss)
//   FoldLink.exe --selftest-handoff    URL normalisation, window titles, and (read-only) the address bar of a
//                                      browser window if one is open
// Output on stdout (pipe it: `FoldLink.exe --selftest-transfer | Out-Host`); exit code 0 = all passed.
// Everything is written under %TEMP%\FoldLinkSelfTest-*, which is deleted afterwards (never Downloads).
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace FoldLink;

static class SelfTests
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    /// Program.cs: returns the exit code if args asked for a self-test, else null.
    public static int? Run(string[] args)
    {
        Func<int>? test = args.Contains("--selftest-transfer") ? Transfer : args.Contains("--selftest-handoff") ? Handoff
                          : args.Contains("--selftest-display") ? DisplaySelfTest.Run : null;
        if (test == null) return null;
        if (!Console.IsOutputRedirected) AttachConsole(-1);
        try { return test(); }
        catch (Exception e) { Console.WriteLine("FAIL (exception) " + e); return 1; }
    }

    static int _failed, _passed;
    static void Check(bool ok, string what)
    {
        if (ok) _passed++; else _failed++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
    }
    static int Summary(string name)
    {
        Console.WriteLine($"{name}: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    // ================================================================== transfer

    /// One side of the in-memory link: delivers to the peer's engine in order on the peer's own thread.
    sealed class LoopLink : ITransferLink
    {
        public required Channel<object> PeerInbox;
        public volatile bool Down;
        public Func<byte[], byte[]>? Tamper;
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Log = new();   // "type id" of everything sent
        public bool Sent(string type, string id) => Log.Contains(type + " " + id);
        public Task<bool> Send(JsonObject m)
        {
            if (Down) return Task.FromResult(false);
            Log.Enqueue($"{m["t"]} {m["id"]}");
            return Task.FromResult(PeerInbox.Writer.TryWrite(JsonNode.Parse(m.ToJsonString())!.AsObject()));   // as on the wire
        }
        public Task<bool> SendBinary(byte[] data)
        {
            if (Down) return Task.FromResult(false);
            var copy = data.ToArray();
            return Task.FromResult(PeerInbox.Writer.TryWrite(Tamper?.Invoke(copy) ?? copy));
        }
    }

    sealed class Side
    {
        public required Channel<object> Inbox;
        public required TransferEngine Engine;
        public required LoopLink Link;
        public readonly List<SavedFile> Saved = new();
        public void Pump() => Task.Run(async () =>
        {
            await foreach (var o in Inbox.Reader.ReadAllAsync())
                if (o is JsonObject m) Engine.HandleMessage(m); else Engine.HandleBinary((byte[])o);
        });
    }

    static (Side pc, Side phone) Pair(string pcDir, string phoneDir)
    {
        var pcInbox = Channel.CreateUnbounded<object>();
        var phoneInbox = Channel.CreateUnbounded<object>();
        var pcLink = new LoopLink { PeerInbox = phoneInbox };
        var phoneLink = new LoopLink { PeerInbox = pcInbox };
        var pc = new Side { Inbox = pcInbox, Engine = new TransferEngine(pcLink, () => pcDir), Link = pcLink };
        var phone = new Side { Inbox = phoneInbox, Engine = new TransferEngine(phoneLink, () => phoneDir), Link = phoneLink };
        foreach (var s in new Side[] { pc, phone }) { var side = s; side.Engine.Saved += f => { lock (side.Saved) side.Saved.Add(f); }; side.Pump(); }
        return (pc, phone);
    }

    static string Sha(string path) { using var f = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(f)); }

    static void MakeFile(string path, long size)
    {
        var rng = new Random(1234);
        var buf = new byte[1 << 20];
        rng.NextBytes(buf);
        using var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        for (long done = 0; done < size;)
        {
            BitConverter.TryWriteBytes(buf.AsSpan(0, 8), done);    // every MiB differs
            int n = (int)Math.Min(buf.Length, size - done);
            f.Write(buf, 0, n);
            done += n;
        }
    }

    static bool WaitUntil(Func<bool> cond, int ms = 10_000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond()) { if (sw.ElapsedMilliseconds > ms) return false; Thread.Sleep(20); }
        return true;
    }

    static int Transfer()
    {
        // ---- pure logic
        var id = Convert.FromHexString(TransferFrame.NewId());
        var payload = new byte[] { 1, 2, 3, 250 };
        var frame = TransferFrame.Encode(id, 5_000_000_000L, payload);
        Check(TransferFrame.TryDecode(frame, out var fid, out long off, out int ps, out int pl) && fid == Convert.ToHexString(id).ToLowerInvariant()
              && off == 5_000_000_000L && pl == 4 && frame[ps + 3] == 250 && frame.Length == 32, "frame encode/decode round trip");
        Check(frame[0] == 'C' && frame[3] == '1' && frame[20] == 0 && frame[27] == (byte)(5_000_000_000L & 0xff), "frame layout (magic, big-endian offset)");
        Check(!TransferFrame.TryDecode(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0, 0 }, out _, out _, out _, out _), "foreign binary frame not claimed");
        var neg = (byte[])frame.Clone(); neg[20] = 0x80;
        Check(!TransferFrame.TryDecode(neg, out _, out _, out _, out _), "negative offset rejected");
        Check(TransferFrame.IsValidId("0123456789abcdef0123456789ABCDEF") && !TransferFrame.IsValidId("../x") && !TransferFrame.IsValidId(null), "id validation");

        var w = new FlowWindow(8 << 20);
        for (int i = 0; i < 8; i++) w.OnSent(1 << 20);
        Check(!w.CanSend(1) && w.InFlight == 8 << 20, "window full at 8 MiB");
        Check(w.OnAck(4 << 20) && w.CanSend(4 << 20) && !w.CanSend((4 << 20) + 1), "ack opens the window");
        Check(!w.OnAck(3 << 20) && !w.OnAck(9 << 20) && w.Acked == 4 << 20, "stale / impossible acks ignored");

        Check(FileNames.Sanitize("../../Windows/system32/evil.dll") == "evil.dll", "sanitize: path stripped");
        Check(FileNames.Sanitize(@"C:\x\a<b>c:d|e?.txt") == "a_b_c_d_e_.txt", "sanitize: invalid characters");
        Check(FileNames.Sanitize("CON.txt") == "_CON.txt" && FileNames.Sanitize("lpt1") == "_lpt1" && FileNames.Sanitize("console.txt") == "console.txt", "sanitize: reserved names");
        Check(FileNames.Sanitize("name. . .") == "name" && FileNames.Sanitize("..") == "file" && FileNames.Sanitize("") == "file" && FileNames.Sanitize(null) == "file", "sanitize: trailing dots, empty");
        Check(FileNames.Sanitize("a\u0001b\tc.txt") == "a_b_c.txt", "sanitize: control characters");
        Check(FileNames.Sanitize(new string('x', 300) + ".jpeg").Length == 180 && FileNames.Sanitize(new string('x', 300) + ".jpeg").EndsWith(".jpeg"), "sanitize: long names keep the extension");
        Check(FileNames.Numbered("photo.jpg", 2) == "photo (2).jpg" && FileNames.Numbered(".bashrc", 3) == ".bashrc (3)" && FileNames.Numbered("a.tar.gz", 2) == "a.tar (2).gz", "numbered names");
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"D:\x\a.txt", @"D:\x\a (2).txt" };
        Check(FileNames.Unique(@"D:\x", "a.txt", taken.Contains) == "a (3).txt" && FileNames.Unique(@"D:\x", "b.txt", taken.Contains) == "b.txt", "unique names");

        // ---- the --send pipe (own pipe name, never the real one; FoldLink may be running)
        string pipeName = "CustomGalaxy.FoldLink.SelfTest-" + Guid.NewGuid().ToString("N");
        using (var server = SendToFoldFeature.CreatePipe(pipeName))
        {
            var read = Task.Run(() => { server.WaitForConnection(); return SendToFoldFeature.ReadPaths(server); });
            SendToFoldFeature.WritePaths(pipeName, new[] { @"C:\one file.txt", @"relative\ignored.txt", @"D:\two\b.bin" });
            var got = read.Wait(5000) ? read.Result : new List<string>();
            Check(got.SequenceEqual(new[] { @"C:\one file.txt", @"D:\two\b.bin" }), "--send pipe: current-user pipe round trip, relative paths dropped");
        }

        // ---- loopback transfers
        string root = Path.Combine(Path.GetTempPath(), "FoldLinkSelfTest-" + Guid.NewGuid().ToString("N")[..8]);
        string src = Path.Combine(root, "src"), pcDir = Path.Combine(root, "pc"), phoneDir = Path.Combine(root, "phone");
        foreach (var d in new[] { src, pcDir, phoneDir }) Directory.CreateDirectory(d);
        try
        {
            long big = 320L << 20;
            string bigFile = Path.Combine(src, "big video.mp4");
            MakeFile(bigFile, big);
            string want = Sha(bigFile);
            var (pc, phone) = Pair(pcDir, phoneDir);

            var sw = Stopwatch.StartNew();
            long lastProgress = 0;
            var r = pc.Engine.SendFile(bigFile, "send", 0, 1, p => Interlocked.Exchange(ref lastProgress, p), default).Result;
            double secs = sw.Elapsed.TotalSeconds;
            string got = Path.Combine(phoneDir, "big video.mp4");
            Check(r.Ok, $"320 MB loopback PC -> phone ({secs:0.0} s, {big / 1e6 / secs:0} MB/s){(r.Ok ? "" : ": " + r.Why)}");
            Check(File.Exists(got) && new FileInfo(got).Length == big && Sha(got) == want, "received file: size and SHA-256 match");
            Check(Directory.GetFiles(phoneDir, "*.part").Length == 0, "no .part left behind");
            Check(pc.Engine.MaxInFlightSeen <= TransferEngine.WindowBytes && pc.Engine.MaxInFlightSeen > 0, $"never more than 8 MiB unacknowledged (max {pc.Engine.MaxInFlightSeen >> 20} MiB)");
            Check(lastProgress == big, "progress reached 100 %");
            Check(WaitUntil(() => phone.Saved.Count == 1) && phone.Saved[0].Purpose == "send" && phone.Saved[0].Name == "big video.mp4", "Saved event");
            Check(File.Exists(got + ":Zone.Identifier") && File.ReadAllText(got + ":Zone.Identifier").Contains("ZoneId=3"), "Mark of the Web kept through the rename");

            var r2 = pc.Engine.SendFile(bigFile, "send", 0, 1, null, default).Result;
            Check(r2.Ok && File.Exists(Path.Combine(phoneDir, "big video (2).mp4")), "same name again -> \"big video (2).mp4\"");
            File.Delete(Path.Combine(phoneDir, "big video (2).mp4"));

            // the source grows while it is being sent -> fail, not a truncated copy
            string growing = Path.Combine(src, "growing.log");
            MakeFile(growing, 20L << 20);
            bool appended = false;
            var rg = pc.Engine.SendFile(growing, "send", 0, 1, p =>
            {
                if (!appended && p > 0) { appended = true; using var f = new FileStream(growing, FileMode.Append, FileAccess.Write, FileShare.ReadWrite); f.Write(new byte[4096]); }
            }, default).Result;
            Check(!rg.Ok && rg.Why!.Contains("changed") && WaitUntil(() => phone.Engine.ActiveIncoming == 0) && !File.Exists(Path.Combine(phoneDir, "growing.log")),
                  $"file growing during the send is refused ({rg.Why})");

            // sender cancels part-way
            var cts = new CancellationTokenSource();
            var r3 = pc.Engine.SendFile(bigFile, "send", 0, 1, p => { if (p > 50 << 20) cts.Cancel(); }, cts.Token).Result;
            Check(r3.Cancelled, "sender cancel -> Cancelled");
            Check(WaitUntil(() => phone.Engine.ActiveIncoming == 0) && Directory.GetFiles(phoneDir, "*.part").Length == 0
                  && Directory.GetFiles(phoneDir).Length == 1, "receiver dropped the partial file after cancel");

            // a corrupted chunk -> checksum mismatch, nothing kept
            int n = 0;
            pc.Link.Tamper = f => { if (++n == 7) f[^1] ^= 0xff; return f; };
            var r4 = pc.Engine.SendFile(bigFile, "send", 0, 1, null, default).Result;
            pc.Link.Tamper = null;
            Check(!r4.Ok && r4.Why == "checksum mismatch", $"corruption detected ({r4.Why})");
            Check(WaitUntil(() => phone.Engine.ActiveIncoming == 0) && Directory.GetFiles(phoneDir).Length == 1, "corrupted file deleted");

            // link loss part-way
            var lost = pc.Engine.SendFile(bigFile, "send", 0, 1, p =>
            {
                if (p > 40 << 20 && !pc.Link.Down)
                {
                    pc.Link.Down = phone.Link.Down = true;
                    pc.Engine.LinkLost(); phone.Engine.LinkLost();
                }
            }, default);
            var r5 = lost.Result;
            Check(!r5.Ok && !r5.Cancelled, $"link loss fails the send ({r5.Why})");
            Check(WaitUntil(() => phone.Engine.ActiveIncoming == 0 && pc.Engine.ActiveOutgoing == 0) && Directory.GetFiles(phoneDir, "*.part").Length == 0
                  && Directory.GetFiles(phoneDir).Length == 1, "link loss: partial file deleted, nothing pending");
            pc.Link.Down = phone.Link.Down = false;

            // the other direction (phone -> PC, "handoff"), several files incl. an empty one and a hostile name
            string small = Path.Combine(src, "notes.txt"); MakeFile(small, (5 << 20) + 123);
            string empty = Path.Combine(src, "empty.bin"); File.WriteAllBytes(empty, Array.Empty<byte>());
            var a = phone.Engine.SendFile(small, "handoff", 0, 2, null, default).Result;
            var b = phone.Engine.SendFile(empty, "handoff", 1, 2, null, default).Result;
            Check(a.Ok && b.Ok && Sha(Path.Combine(pcDir, "notes.txt")) == Sha(small) && new FileInfo(Path.Combine(pcDir, "empty.bin")).Length == 0,
                  "phone -> PC handoff batch (5 MB + empty file)");
            Check(WaitUntil(() => pc.Saved.Count == 2) && pc.Saved[1].Index == 1 && pc.Saved[1].Count == 2 && pc.Saved[1].Purpose == "handoff", "batch index/count reach the receiver");

            // hostile offers straight into the receiver
            string evilId = TransferFrame.NewId();
            phone.Link.PeerInbox.Writer.TryWrite(new JsonObject { ["t"] = "file.offer", ["id"] = evilId, ["name"] = "..\\..\\evil.exe", ["size"] = 3, ["purpose"] = "send" });
            phone.Link.PeerInbox.Writer.TryWrite(TransferFrame.Encode(Convert.FromHexString(evilId), 0, new byte[] { 1, 2, 3 }));
            phone.Link.PeerInbox.Writer.TryWrite(new JsonObject { ["t"] = "file.done", ["id"] = evilId, ["sha256"] = Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 })) });
            Check(WaitUntil(() => File.Exists(Path.Combine(pcDir, "evil.exe"))) && !File.Exists(Path.Combine(root, "evil.exe")), "path traversal in a name stays in the folder");
            string bigId = TransferFrame.NewId();
            phone.Link.PeerInbox.Writer.TryWrite(new JsonObject { ["t"] = "file.offer", ["id"] = bigId, ["name"] = "huge", ["size"] = TransferEngine.MaxFileSize + 1, ["purpose"] = "send" });
            string badId = TransferFrame.NewId();
            phone.Link.PeerInbox.Writer.TryWrite(new JsonObject { ["t"] = "file.offer", ["id"] = badId, ["name"] = "x", ["size"] = 10, ["purpose"] = "send" });
            phone.Link.PeerInbox.Writer.TryWrite(TransferFrame.Encode(Convert.FromHexString(badId), 4, new byte[] { 1 }));   // gap
            Check(WaitUntil(() => pc.Link.Sent("file.reject", bigId) && pc.Link.Sent("file.cancel", badId) && pc.Engine.ActiveIncoming == 0)
                  && !File.Exists(Path.Combine(pcDir, "huge")) && !File.Exists(Path.Combine(pcDir, "x"))
                  && Directory.GetFiles(pcDir, "*.part").Length == 0, "oversized offer refused, out-of-order chunk aborts and cleans up");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (Exception e) { Console.WriteLine("note: could not delete " + root + ": " + e.Message); }
        }
        return Summary("selftest-transfer");
    }

    // ================================================================== handoff

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    delegate bool EnumProc(IntPtr hwnd, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);

    static int Handoff()
    {
        var cases = new (string? input, string? want)[]
        {
            ("https://example.com/a?b=1#c", "https://example.com/a?b=1#c"),
            ("example.com/path", "https://example.com/path"),
            ("www.youtube.com/watch?v=abc&t=42", "https://www.youtube.com/watch?v=abc&t=42"),
            ("  github.com  ", "https://github.com/"),
            ("http://intranet.local:8080/x", "http://intranet.local:8080/x"),
            ("localhost:3000/app", "http://localhost:3000/app"),
            ("192.168.1.10/admin", "http://192.168.1.10/admin"),
            ("10.0.0.2:8443", "http://10.0.0.2:8443/"),
            ("169.254.10.1", "http://169.254.10.1/"),
            ("nas.local:5000/files", "http://nas.local:5000/files"),
            ("printer.lan", "http://printer.lan/"),
            ("router", "http://router/"),
            ("[fe80::1]/x", "http://[fe80::1]/x"),
            ("8.8.8.8", "http://8.8.8.8/"),
            ("123", null), ("1.2", null), ("-bad-.com", null),
            ("HTTPS://EXAMPLE.COM", "https://example.com/"),
            ("chrome://settings", null), ("edge://newtab", null), ("about:blank", null), ("file:///C:/Windows/win.ini", null),
            ("javascript:alert(1)", null), ("data:text/html,hi", null), ("ftp://x.org/f", null),
            ("how to bake bread", null), ("bread!", null), ("", null), (null, null),
            ("https://user:pw@example.com/", null), ("https://", null), (".com", null),
        };
        foreach (var (input, want) in cases)
        {
            string? got = HandoffUrl.Normalize(input);
            Check(got == want, $"normalize {Show(input)} -> {Show(got)}{(got == want ? "" : " (wanted " + Show(want) + ")")}");
        }
        Check(BrowserUrl.PageTitle("Pull requests - Google Chrome") == "Pull requests", "title: Chrome");
        Check(BrowserUrl.PageTitle("Inbox - Personal - Microsoft\u200b Edge") == "Inbox", "title: Edge with profile");
        Check(BrowserUrl.PageTitle("A - B \u2014 Mozilla Firefox") == "A - B", "title: Firefox keeps inner dashes");
        Check(BrowserUrl.PageTitle("Notepad") == "Notepad", "title: other windows unchanged");
        Check(HandoffUrl.IsLoopback("http://localhost:3000/") && HandoffUrl.IsLoopback("http://127.0.0.1/") && HandoffUrl.IsLoopback("http://[::1]/")
              && HandoffUrl.IsLoopback("http://app.localhost/") && !HandoffUrl.IsLoopback("http://192.168.1.10/") && !HandoffUrl.IsLoopback("https://example.com/"),
              "loopback links are refused for the Fold");

        // read-only: the browser window in front, else the top-most visible browser window
        IntPtr fg = GetForegroundWindow(), found = IntPtr.Zero;
        if (BrowserUrl.IsBrowser(fg)) found = fg;
        else EnumWindows((h, _) => { if (IsWindowVisible(h) && BrowserUrl.IsBrowser(h)) { found = h; return false; } return true; }, IntPtr.Zero);
        if (found == IntPtr.Zero) Console.WriteLine("SKIP no browser window open (live address-bar read not tested)");
        else
        {
            var sw = Stopwatch.StartNew();
            BrowserUrl.Result? r = null;
            var t = Task.Run(() => BrowserUrl.Read(found));
            bool finished = t.Wait(5000);
            if (finished) r = t.Result;
            string? url = HandoffUrl.Normalize(r?.Url);
            string where = found == fg ? "foreground" : "background";
            // print only the scheme and host (privacy)
            Check(finished && url != null, $"read the address bar of a {where} {r?.Browser ?? "browser"} window in {sw.ElapsedMilliseconds} ms -> " +
                  (url != null ? new Uri(url).GetLeftPart(UriPartial.Authority) + "/..." : r == null ? "nothing (maybe an empty new tab)" : "not an http(s) URL"));
        }
        return Summary("selftest-handoff");
    }

    static string Show(string? s) => s == null ? "null" : "\"" + s + "\"";
}
