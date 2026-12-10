// The shared file-transfer engine (items #15 Send to Fold and H Handoff), PC side. Both directions, files up to
// TransferEngine.MaxFileSize. Protocol (docs/protocol/foldlink.md, "file."):
//   sender -> file.offer{id, name, size, mime, purpose, count?, index?}; receiver -> file.accept{id} | file.reject{id, why}
//   chunks: binary frames "CGF1" + id (16 raw bytes) + offset (int64 BE) + payload (<= 1 MiB)
//   receiver -> file.ack{id, received} at least every 4 MiB; the sender keeps <= 8 MiB unacknowledged
//   sender -> file.done{id, sha256}; receiver verifies size + hash -> file.saved{id, ok, why?}
//   file.cancel{id} either way; link loss aborts every transfer and deletes partial data.
// The engine only needs ITransferLink, so the self-test (SelfTests.cs) can wire two engines back to back in memory.
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace FoldLink;

/// What the engine needs from the link. Calls come from any thread.
interface ITransferLink
{
    Task<bool> Send(JsonObject m);
    Task<bool> SendBinary(byte[] data);
}

/// "CGF1" + id (16) + offset (int64 big-endian) + payload.
static class TransferFrame
{
    public static readonly byte[] Magic = { (byte)'C', (byte)'G', (byte)'F', (byte)'1' };
    public const int HeaderSize = 4 + 16 + 8;
    public const int MaxPayload = 1 << 20;

    public static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static bool IsValidId(string? id) => id is { Length: 32 } && id.All(Uri.IsHexDigit);

    /// A frame with room for `payloadLength` bytes after the header (the caller fills them in at HeaderSize).
    public static byte[] Allocate(byte[] id, long offset, int payloadLength)
    {
        if (id.Length != 16) throw new ArgumentException("id must be 16 bytes");
        if (payloadLength < 0 || payloadLength > MaxPayload) throw new ArgumentOutOfRangeException(nameof(payloadLength));
        var f = new byte[HeaderSize + payloadLength];
        Magic.CopyTo(f, 0);
        id.CopyTo(f, 4);
        BinaryPrimitives.WriteInt64BigEndian(f.AsSpan(20, 8), offset);
        return f;
    }

    public static byte[] Encode(byte[] id, long offset, ReadOnlySpan<byte> payload)
    {
        var f = Allocate(id, offset, payload.Length);
        payload.CopyTo(f.AsSpan(HeaderSize));
        return f;
    }

    /// False for anything that isn't a well-formed CGF1 frame (other features' binary frames).
    public static bool TryDecode(byte[] data, out string id, out long offset, out int payloadStart, out int payloadLength)
    {
        id = ""; offset = 0; payloadStart = HeaderSize; payloadLength = 0;
        if (data.Length < HeaderSize || !data.AsSpan(0, 4).SequenceEqual(Magic)) return false;
        payloadLength = data.Length - HeaderSize;
        if (payloadLength > MaxPayload) return false;
        offset = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(20, 8));
        if (offset < 0) return false;
        id = Convert.ToHexString(data, 4, 16).ToLowerInvariant();
        return true;
    }
}

/// Sender-side flow control: at most Limit bytes sent but not yet acknowledged.
sealed class FlowWindow
{
    public long Limit { get; }
    public long Sent { get; private set; }
    public long Acked { get; private set; }
    public long InFlight => Sent - Acked;
    public FlowWindow(long limit) => Limit = limit;
    public bool CanSend(int n) => InFlight + n <= Limit;
    public void OnSent(int n) { if (!CanSend(n)) throw new InvalidOperationException("window exceeded"); Sent += n; }
    /// An ack carries the receiver's running total; stale or impossible values are ignored (false).
    public bool OnAck(long received)
    {
        if (received < Acked || received > Sent) return false;
        Acked = received;
        return true;
    }
}

/// File names that arrive over the link -> safe Windows file names; "name (2).ext" when taken.
static class FileNames
{
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };
    const int MaxLength = 180;

    public static string Sanitize(string? name)
    {
        string s = name ?? "";
        int cut = Math.Max(s.LastIndexOf('/'), s.LastIndexOf('\\'));   // never a path, only the last segment
        if (cut >= 0) s = s[(cut + 1)..];
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char c in s) sb.Append(c < 32 || c == 127 || "<>:\"|?*".Contains(c) ? '_' : c);
        s = sb.ToString().Trim().TrimEnd('.', ' ');
        if (s.Trim('.', '_', ' ').Length == 0) s = "file";
        string stem = s.Split('.')[0].TrimEnd(' ');
        if (Reserved.Contains(stem)) s = "_" + s;
        if (s.Length > MaxLength)
        {
            string ext = Path.GetExtension(s);
            if (ext.Length > 20) ext = "";
            s = s[..(MaxLength - ext.Length)].TrimEnd('.', ' ') + ext;
        }
        return s;
    }

    /// "name.ext" -> "name (n).ext"; "archive.tar.gz" keeps ".gz" only (like Explorer).
    public static string Numbered(string name, int n)
    {
        if (n <= 1) return name;
        string ext = Path.GetExtension(name);
        string stem = name[..^ext.Length];
        if (stem.Length == 0) { stem = name; ext = ""; }      // ".bashrc"
        return $"{stem} ({n}){ext}";
    }

    /// A name not taken in `dir` (also avoiding `alsoTaken`, e.g. names being written right now).
    public static string Unique(string dir, string name, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        for (int n = 1; n < 10000; n++)
        {
            string candidate = Numbered(name, n);
            if (!exists(Path.Combine(dir, candidate))) return candidate;
        }
        return Numbered(name, Environment.TickCount & 0x7fffffff);
    }

    public static string GuessMime(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp",
        ".heic" => "image/heic", ".bmp" => "image/bmp", ".svg" => "image/svg+xml",
        ".mp4" => "video/mp4", ".mov" => "video/quicktime", ".mkv" => "video/x-matroska", ".webm" => "video/webm",
        ".mp3" => "audio/mpeg", ".m4a" => "audio/mp4", ".wav" => "audio/wav", ".flac" => "audio/flac", ".ogg" => "audio/ogg",
        ".pdf" => "application/pdf", ".txt" or ".log" => "text/plain", ".csv" => "text/csv", ".html" or ".htm" => "text/html",
        ".json" => "application/json", ".zip" => "application/zip", ".7z" => "application/x-7z-compressed",
        ".apk" => "application/vnd.android.package-archive",
        ".doc" => "application/msword", ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel", ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".ppt" => "application/vnd.ms-powerpoint", ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream",
    };

    public static string Size(long b) => b switch
    {
        < 1000 => $"{b} bytes",
        < 1000_000 => $"{b / 1e3:0.#} KB",
        < 1000_000_000 => $"{b / 1e6:0.#} MB",
        _ => $"{b / 1e9:0.##} GB",
    };
}

/// The user's Downloads folder (SHGetKnownFolderPath; it can be redirected, so not %USERPROFILE%\Downloads).
static class KnownFolders
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    public static string Downloads()
    {
        if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out IntPtr p) == 0)
        {
            try { return Marshal.PtrToStringUni(p)!; } finally { Marshal.FreeCoTaskMem(p); }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}

sealed record SavedFile(string Path, string Name, long Size, string Purpose, int Index, int Count);
sealed record SendOutcome(bool Ok, bool Cancelled, string? Why);

sealed class TransferEngine
{
    public const long MaxFileSize = 16L << 30;            // 16 GB
    public const int ChunkSize = TransferFrame.MaxPayload;
    public const long WindowBytes = 8L << 20;
    public const long AckEvery = 4L << 20;
    public const int MaxIncoming = 4;
    const long FreeSpaceMargin = 512L << 20;
    static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(30);
    static readonly TimeSpan SavedTimeout = TimeSpan.FromMinutes(2);
    static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);
    static readonly HashSet<string> Purposes = new() { "send", "handoff" };

    public static readonly IReadOnlyCollection<string> MessageTypes = new[]
        { "file.offer", "file.accept", "file.reject", "file.ack", "file.done", "file.saved", "file.cancel" };

    readonly ITransferLink _link;
    readonly Func<string> _dir;
    readonly object _lock = new();
    readonly Dictionary<string, Incoming> _in = new();
    readonly Dictionary<string, Outgoing> _out = new();
    readonly System.Threading.Timer _watchdog;

    /// A file arrived and was verified (raised on a worker thread).
    public event Action<SavedFile>? Saved;
    /// An incoming file started (name, size, purpose) or failed (name, why). Worker threads.
    public event Action<string, long, string>? IncomingStarted;
    public event Action<string, string>? IncomingFailed;
    /// Self-test instrumentation.
    public long MaxInFlightSeen;
    public int ActiveIncoming { get { lock (_lock) return _in.Count; } }
    public int ActiveOutgoing { get { lock (_lock) return _out.Count; } }

    public TransferEngine(ITransferLink link, Func<string> incomingDir)
    {
        _link = link; _dir = incomingDir;
        _watchdog = new System.Threading.Timer(_ => Watchdog(), null, 15_000, 15_000);
    }

    // ---------------------------------------------------------------- receiving

    sealed class Incoming
    {
        public required string Id, Name, Purpose, PartPath;
        public required long Size;
        public required int Index, Count;
        public required FileStream Stream;
        public readonly IncrementalHash Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public readonly Channel<object> Queue = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
        public long Enqueued;                    // handler thread
        public long Written;                     // writer task (read by the handler: Interlocked)
        public long LastAck;
        public long LastActivity = Environment.TickCount64;
        public volatile bool Aborted;
    }
    sealed record Chunk(byte[] Data, int Start, int Length);
    sealed record Done(string Sha);
    sealed record Abort(string Why, bool TellPeer);

    /// file.* messages (any thread, but in the order they arrived together with binary frames). True if handled.
    public bool HandleMessage(JsonObject m)
    {
        string t = Str(m, "t") ?? "";
        string? id = Str(m, "id");
        if (!TransferFrame.IsValidId(id)) return t.StartsWith("file.");
        id = id!.ToLowerInvariant();
        switch (t)
        {
            case "file.offer": OnOffer(id, m); return true;
            case "file.done":
                lock (_lock) if (_in.TryGetValue(id, out var d)) d.Queue.Writer.TryWrite(new Done(Str(m, "sha256") ?? ""));
                return true;
            case "file.cancel":
                Incoming? x; Outgoing? o;
                lock (_lock) { _in.TryGetValue(id, out x); _out.TryGetValue(id, out o); }
                if (x != null) AbortIncoming(x, "cancelled by the sender", tellPeer: false);
                o?.Fail("cancelled on the other side");
                return true;
        }
        Outgoing? og;
        lock (_lock) _out.TryGetValue(id, out og);
        if (og == null) return true;
        switch (t)
        {
            case "file.accept": og.Accept.TrySetResult(null); break;
            case "file.reject": og.Accept.TrySetResult(Str(m, "why") ?? "refused"); break;
            case "file.ack":
                long received = Num(m, "received");
                bool accepted;
                lock (_lock) accepted = og.Window.OnAck(received);
                if (accepted) { Interlocked.Exchange(ref og.Acked, received); og.Signal.Release(); }
                break;
            case "file.saved":
                og.Saved.TrySetResult((Bool(m, "ok"), Str(m, "why")));
                break;
        }
        return true;
    }

    /// Binary frames: claims CGF1 frames of an incoming transfer it knows (false otherwise).
    public bool HandleBinary(byte[] data)
    {
        if (!TransferFrame.TryDecode(data, out string id, out long offset, out int start, out int len)) return false;
        Incoming? x;
        lock (_lock) _in.TryGetValue(id, out x);
        if (x == null) return false;
        if (x.Aborted) return true;
        if (offset != x.Enqueued || len == 0 || x.Enqueued + len > x.Size)
        {
            AbortIncoming(x, $"bad chunk at {offset}", tellPeer: true);
            return true;
        }
        x.Enqueued += len;
        if (x.Enqueued - Interlocked.Read(ref x.Written) > WindowBytes + ChunkSize)
        {
            AbortIncoming(x, "the sender ignored flow control", tellPeer: true);
            return true;
        }
        x.LastActivity = Environment.TickCount64;
        x.Queue.Writer.TryWrite(new Chunk(data, start, len));
        return true;
    }

    void OnOffer(string id, JsonObject m)
    {
        string name = FileNames.Sanitize(Str(m, "name"));
        long size = Num(m, "size");
        string purpose = Str(m, "purpose") ?? "send";
        int count = (int)Math.Clamp(Num(m, "count", 1), 1, 100_000);
        int index = (int)Math.Clamp(Num(m, "index", 0), 0, count - 1);
        string? why = null;
        lock (_lock)
        {
            if (_in.ContainsKey(id) || _out.ContainsKey(id)) why = "duplicate id";
            else if (_in.Count >= MaxIncoming) why = "busy";
        }
        if (why == null && !Purposes.Contains(purpose)) why = "unknown purpose";
        else if (why == null && (size < 0 || size > MaxFileSize)) why = $"too large (limit {FileNames.Size(MaxFileSize)})";

        string dir = "";
        if (why == null)
        {
            try
            {
                dir = _dir();
                Directory.CreateDirectory(dir);
                long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace;
                long reserved;   // still to come for transfers already accepted
                lock (_lock) reserved = _in.Values.Sum(o => o.Size - Interlocked.Read(ref o.Written));
                if (free - reserved < size + FreeSpaceMargin) why = "not enough space on the PC";
            }
            catch (Exception e) { why = "no download folder: " + e.Message; }
        }
        if (why != null) { _ = _link.Send(Msg("file.reject", id).With("why", why)); Paths.Log($"file: rejected {name}: {why}"); return; }

        FileStream? fs = null; string part = "";
        for (int n = 1; fs == null && n < 1000; n++)
        {
            part = Path.Combine(dir, FileNames.Numbered(name, n) + ".part");
            try { fs = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous); }
            catch (IOException) when (File.Exists(part)) { }
            catch (Exception e)
            {
                _ = _link.Send(Msg("file.reject", id).With("why", "cannot write: " + e.Message));
                return;
            }
        }
        if (fs == null) { _ = _link.Send(Msg("file.reject", id).With("why", "cannot create file")); return; }
        WriteMarkOfTheWeb(part);   // on the .part already; the stream survives the rename

        var x = new Incoming
        {
            Id = id, Name = name, Size = size, Purpose = purpose, Index = index, Count = count, PartPath = part, Stream = fs,
        };
        lock (_lock) _in[id] = x;
        _ = Task.Run(() => Writer(x, dir));
        _ = _link.Send(Msg("file.accept", id));
        Paths.Log($"file: receiving {name} ({size} bytes, {purpose})");
        IncomingStarted?.Invoke(name, size, purpose);
    }

    async Task Writer(Incoming x, string dir)
    {
        string? failure = null; bool tellPeer = false;
        try
        {
            await foreach (var w in x.Queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (w is Abort a) { failure = a.Why; tellPeer = a.TellPeer; break; }
                if (x.Aborted) continue;
                if (w is Chunk c)
                {
                    await x.Stream.WriteAsync(c.Data.AsMemory(c.Start, c.Length)).ConfigureAwait(false);
                    x.Hash.AppendData(c.Data, c.Start, c.Length);
                    Interlocked.Add(ref x.Written, c.Length);
                    if (x.Written - x.LastAck >= AckEvery)
                    {
                        x.LastAck = x.Written;
                        await _link.Send(Msg("file.ack", x.Id).With("received", x.Written)).ConfigureAwait(false);
                    }
                }
                else if (w is Done d)
                {
                    await x.Stream.FlushAsync().ConfigureAwait(false);
                    x.Stream.Dispose();
                    string sha = Convert.ToHexString(x.Hash.GetHashAndReset()).ToLowerInvariant();
                    x.Hash.Dispose();
                    if (x.Written != x.Size) { failure = $"size mismatch ({x.Written} of {x.Size})"; break; }
                    if (!string.Equals(sha, d.Sha, StringComparison.OrdinalIgnoreCase)) { failure = "checksum mismatch"; break; }
                    string final = MoveIntoPlace(x, dir);
                    lock (_lock) _in.Remove(x.Id);
                    await _link.Send(Msg("file.saved", x.Id).With("ok", true)).ConfigureAwait(false);
                    Paths.Log($"file: saved {final}");
                    Saved?.Invoke(new SavedFile(final, Path.GetFileName(final), x.Size, x.Purpose, x.Index, x.Count));
                    return;
                }
            }
        }
        catch (Exception e) { failure = e.Message; tellPeer = true; }
        string why = failure ?? "stopped";

        // failed or cancelled: remove the partial file
        x.Aborted = true;
        try { x.Stream.Dispose(); } catch { }
        try { File.Delete(x.PartPath); } catch (Exception e) { Paths.Log($"file: could not delete {x.PartPath}: {e.Message}"); }
        lock (_lock) _in.Remove(x.Id);
        try { x.Hash.Dispose(); } catch { }
        if (tellPeer) await _link.Send(Msg("file.cancel", x.Id)).ConfigureAwait(false);
        else if (why == "checksum mismatch" || why.StartsWith("size mismatch"))
            await _link.Send(Msg("file.saved", x.Id).With("ok", false).With("why", why)).ConfigureAwait(false);
        Paths.Log($"file: {x.Name} not saved: {why}");
        IncomingFailed?.Invoke(x.Name, why);
    }

    static string MoveIntoPlace(Incoming x, string dir)
    {
        for (int attempt = 0; ; attempt++)
        {
            string final = Path.Combine(dir, FileNames.Unique(dir, x.Name));
            try
            {
                File.Move(x.PartPath, final, overwrite: false);
                return final;
            }
            catch (IOException) when (attempt < 20 && File.Exists(final)) { }   // lost a race for the name
        }
    }

    void AbortIncoming(Incoming x, string why, bool tellPeer)
    {
        if (x.Aborted) return;
        x.Aborted = true;
        x.Queue.Writer.TryWrite(new Abort(why, tellPeer));
    }

    // ---------------------------------------------------------------- sending

    sealed class Outgoing
    {
        public required string Id;
        public readonly FlowWindow Window = new(WindowBytes);
        public readonly SemaphoreSlim Signal = new(0);
        public readonly TaskCompletionSource<string?> Accept = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<(bool ok, string? why)> Saved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile string? Failure;
        public long Acked;
        public void Fail(string why)
        {
            Failure ??= why;
            Accept.TrySetResult(why);
            Saved.TrySetResult((false, why));
            Signal.Release();
        }
    }

    sealed class TransferFailed(string why) : Exception(why);

    /// Sends one file; progress reports bytes acknowledged by the receiver. Never throws.
    public async Task<SendOutcome> SendFile(string path, string purpose, int index, int count, Action<long>? progress, CancellationToken ct)
    {
        var o = new Outgoing { Id = TransferFrame.NewId() };
        string name = Path.GetFileName(path);
        lock (_lock) _out[o.Id] = o;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16,
                                          FileOptions.SequentialScan | FileOptions.Asynchronous);
            long size = fs.Length;
            if (size > MaxFileSize) return new SendOutcome(false, false, $"{name} is larger than {FileNames.Size(MaxFileSize)}");
            var offer = Msg("file.offer", o.Id).With("name", name).With("size", size).With("mime", FileNames.GuessMime(name))
                .With("purpose", purpose).With("count", count).With("index", index);
            if (!await _link.Send(offer).ConfigureAwait(false)) return new SendOutcome(false, false, "Fold not connected");
            string? refused = await o.Accept.Task.WaitAsync(ReplyTimeout, ct).ConfigureAwait(false);
            if (refused != null) return new SendOutcome(false, false, refused);

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] idBytes = Convert.FromHexString(o.Id);
            long offset = 0;
            while (offset < size)
            {
                int want = (int)Math.Min(ChunkSize, size - offset);
                await WaitForWindow(o, want, ct).ConfigureAwait(false);
                byte[] frame = TransferFrame.Allocate(idBytes, offset, want);
                int got = 0;
                while (got < want)
                {
                    int n = await fs.ReadAsync(frame.AsMemory(TransferFrame.HeaderSize + got, want - got), ct).ConfigureAwait(false);
                    if (n == 0) throw new TransferFailed($"{name} changed while it was being sent");
                    got += n;
                }
                hash.AppendData(frame, TransferFrame.HeaderSize, want);
                lock (_lock)
                {
                    o.Window.OnSent(want);
                    if (o.Window.InFlight > MaxInFlightSeen) MaxInFlightSeen = o.Window.InFlight;
                }
                if (!await _link.SendBinary(frame).ConfigureAwait(false)) throw new TransferFailed("Fold disconnected");
                offset += want;
                progress?.Invoke(Interlocked.Read(ref o.Acked));
            }
            // the file grew while it was being sent: fail rather than save a truncated copy
            if (await fs.ReadAsync(new byte[1], ct).ConfigureAwait(false) > 0) throw new TransferFailed($"{name} changed while it was being sent");
            string sha = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (!await _link.Send(Msg("file.done", o.Id).With("sha256", sha)).ConfigureAwait(false)) throw new TransferFailed("Fold disconnected");
            var (ok, why) = await o.Saved.Task.WaitAsync(SavedTimeout, ct).ConfigureAwait(false);
            progress?.Invoke(size);
            return ok ? new SendOutcome(true, false, null) : new SendOutcome(false, false, why ?? "not saved");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await _link.Send(Msg("file.cancel", o.Id)).ConfigureAwait(false);
            return new SendOutcome(false, true, "cancelled");
        }
        catch (TimeoutException)
        {
            await _link.Send(Msg("file.cancel", o.Id)).ConfigureAwait(false);
            return new SendOutcome(false, false, "the Fold stopped responding");
        }
        catch (TransferFailed e)
        {
            if (o.Failure == null) await _link.Send(Msg("file.cancel", o.Id)).ConfigureAwait(false);
            return new SendOutcome(false, false, e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _link.Send(Msg("file.cancel", o.Id)).ConfigureAwait(false);
            return new SendOutcome(false, false, $"{name}: {e.Message}");
        }
        finally
        {
            lock (_lock) _out.Remove(o.Id);
        }
    }

    async Task WaitForWindow(Outgoing o, int n, CancellationToken ct)
    {
        while (true)
        {
            lock (_lock)
            {
                if (o.Failure != null) throw new TransferFailed(o.Failure);
                if (o.Window.CanSend(n)) return;
            }
            if (!await o.Signal.WaitAsync(StallTimeout, ct).ConfigureAwait(false)) throw new TimeoutException();
        }
    }

    // ---------------------------------------------------------------- link loss, stalls

    /// The link dropped: abort everything and delete partial files.
    public void LinkLost()
    {
        List<Incoming> ins; List<Outgoing> outs;
        lock (_lock) { ins = _in.Values.ToList(); outs = _out.Values.ToList(); }
        foreach (var x in ins) AbortIncoming(x, "link lost", tellPeer: false);
        foreach (var o in outs) o.Fail("Fold disconnected");
    }

    void Watchdog()
    {
        List<Incoming> stalled;
        long now = Environment.TickCount64;
        lock (_lock) stalled = _in.Values.Where(x => now - x.LastActivity > StallTimeout.TotalMilliseconds * 2).ToList();
        foreach (var x in stalled) AbortIncoming(x, "stalled", tellPeer: true);
    }

    // ---------------------------------------------------------------- helpers

    static JsonObject Msg(string t, string id) => new() { ["t"] = t, ["id"] = id };
    static string? Str(JsonObject m, string k) => SafeJson.Str(m, k);
    static long Num(JsonObject m, string k, long dflt = -1) => SafeJson.Long(m, k, dflt);
    static bool Bool(JsonObject m, string k) => SafeJson.Bool(m, k);

    /// Mark of the Web: Windows treats the file like a download from the internet (SmartScreen, Office protected view).
    /// Written on the .part (NTFS keeps alternate streams through the rename). Best effort.
    static void WriteMarkOfTheWeb(string path)
    {
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (Exception e) { Paths.Log("file: no Mark of the Web: " + e.Message); }
    }
}

/// Reading fields of messages from the link without throwing on wrong types or malformed values.
static class SafeJson
{
    public static string? Str(JsonObject m, string k) =>
        m.TryGetPropertyValue(k, out var n) && n is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    public static long Long(JsonObject m, string k, long dflt = -1)
    {
        if (!m.TryGetPropertyValue(k, out var n) || n is not JsonValue v) return dflt;
        if (v.TryGetValue(out long l)) return l;
        if (v.TryGetValue(out int i)) return i;
        return v.TryGetValue(out double d) && d >= long.MinValue && d <= long.MaxValue && d == Math.Floor(d) ? (long)d : dflt;
    }

    public static bool Bool(JsonObject m, string k) =>
        m.TryGetPropertyValue(k, out var n) && n is JsonValue v && v.TryGetValue(out bool b) && b;
}

static class TransferJsonExtensions
{
    public static JsonObject With(this JsonObject o, string key, JsonNode? value) { o[key] = value; return o; }
}
