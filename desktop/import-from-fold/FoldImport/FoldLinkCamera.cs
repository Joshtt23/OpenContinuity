// Client of FoldLink's Take Photo pipe (docs/protocol/foldlink.md, "Take Photo pipe"): FoldLink relays the Fold's
// camera (live preview frames + the full-resolution photo) to FoldCameraForm.
// Trust: the pipe is current-user-only on FoldLink's side; here we also check that the process serving the pipe runs
// as the current user before sending or accepting anything.
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;

namespace FoldImport;

sealed class FoldLinkCamera : IDisposable
{
    public const int MaxJson = 1 << 20, MaxFrame = 64 << 20, MaxPhoto = 256 << 20;

    /// "" for the real FoldLink; the test harness uses a suffix (--foldlink-instance).
    public static string InstanceSuffix = "";
    public static string PipeName => $"CustomGalaxy.FoldLink.Camera.{WindowsIdentity.GetCurrent().User!.Value}{InstanceSuffix}";

    readonly NamedPipeClientStream _pipe;
    readonly SemaphoreSlim _write = new(1, 1);

    /// A message, with the JPEG that follows it for "frame" and "photo" (null otherwise). Raised on a reader thread.
    public event Action<JsonObject, byte[]?>? Message;
    /// The pipe closed (FoldLink ended the session or quit). Raised once on a reader thread.
    public event Action? Closed;

    FoldLinkCamera(NamedPipeClientStream p) { _pipe = p; }

    /// Connects to FoldLink (short timeout). Null if FoldLink isn't running or the pipe isn't served by this user.
    public static FoldLinkCamera? TryConnect(int timeoutMs = 400)
    {
        // Identification: the server may learn who we are but can't act as us
        var p = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            p.Connect(timeoutMs);
            if (!ServerIsCurrentUser(p)) { p.Dispose(); return null; }
            return new FoldLinkCamera(p);
        }
        catch { p.Dispose(); return null; }
    }

    /// Sends {"t":"open"} and waits for FoldLink's first answer. Null on timeout or a closed pipe.
    public async Task<JsonObject?> OpenAsync(string facing, int timeoutMs = 3000)
    {
        await SendAsync(new JsonObject { ["t"] = "open", ["facing"] = facing });
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            var f = await ReadFrame(cts.Token, MaxFrame);
            return f is { kind: 'J' } ? JsonNode.Parse(f.Value.payload) as JsonObject : null;
        }
        catch { return null; }
    }

    /// After OpenAsync: read everything else on a background task.
    public void StartReading() => _ = Task.Run(ReadLoop);

    async Task ReadLoop()
    {
        try
        {
            while (true)
            {
                var f = await ReadFrame(default, MaxFrame);
                if (f == null || f.Value.kind != 'J') break;
                if (JsonNode.Parse(f.Value.payload) is not JsonObject m) continue;
                byte[]? bin = null;
                if (m["t"]?.ToString() is "frame" or "photo")
                {
                    var b = await ReadFrame(default, m["t"]?.ToString() == "photo" ? MaxPhoto : MaxFrame);
                    if (b == null || b.Value.kind != 'B') break;
                    bin = b.Value.payload;
                }
                Message?.Invoke(m, bin);
            }
        }
        catch { }
        finally { Closed?.Invoke(); }
    }

    public async Task SendAsync(JsonObject m)
    {
        byte[] payload = Encoding.UTF8.GetBytes(m.ToJsonString());
        var f = new byte[5 + payload.Length];
        f[0] = (byte)'J';
        BitConverter.TryWriteBytes(f.AsSpan(1, 4), payload.Length);
        payload.CopyTo(f, 5);
        await _write.WaitAsync().ConfigureAwait(false);
        try { await _pipe.WriteAsync(f).ConfigureAwait(false); await _pipe.FlushAsync().ConfigureAwait(false); }
        finally { _write.Release(); }
    }

    /// Fire-and-forget send (button clicks); a broken pipe shows up as Closed.
    public void Send(JsonObject m) => _ = SendAsync(m).ContinueWith(_ => { }, TaskScheduler.Default);

    /// One frame; a 'B' frame may be at most maxBinary bytes (256 MiB for a photo, 64 MiB otherwise).
    async Task<(char kind, byte[] payload)?> ReadFrame(CancellationToken ct, int maxBinary)
    {
        var head = new byte[5];
        if (!await ReadAll(head, ct).ConfigureAwait(false)) return null;
        char kind = (char)head[0];
        int len = BitConverter.ToInt32(head, 1);
        if ((kind != 'J' && kind != 'B') || len < 0 || len > (kind == 'J' ? MaxJson : maxBinary)) throw new InvalidDataException($"bad frame {kind} {len}");
        var data = GC.AllocateUninitializedArray<byte>(len);
        if (!await ReadAll(data, ct).ConfigureAwait(false)) return null;
        return (kind, data);
    }

    async Task<bool> ReadAll(byte[] buf, CancellationToken ct)
    {
        int off = 0;
        while (off < buf.Length)
        {
            int n = await _pipe.ReadAsync(buf.AsMemory(off), ct).ConfigureAwait(false);
            if (n == 0) return false;
            off += n;
        }
        return true;
    }

    public void Dispose() { try { _pipe.Dispose(); } catch { } }

    // ---- who serves the pipe ----------------------------------------------------------------------------------

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, TOKEN_QUERY = 0x8;

    /// The process at the other end of the pipe runs as the current user.
    public static bool ServerIsCurrentUser(NamedPipeClientStream p)
    {
        IntPtr proc = IntPtr.Zero, token = IntPtr.Zero;
        try
        {
            if (!GetNamedPipeServerProcessId(p.SafePipeHandle.DangerousGetHandle(), out uint pid)) return false;
            proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (proc == IntPtr.Zero || !OpenProcessToken(proc, TOKEN_QUERY, out token)) return false;
            using var id = new WindowsIdentity(token);
            return id.User != null && id.User == WindowsIdentity.GetCurrent().User;
        }
        catch { return false; }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
            if (proc != IntPtr.Zero) CloseHandle(proc);
        }
    }
}
