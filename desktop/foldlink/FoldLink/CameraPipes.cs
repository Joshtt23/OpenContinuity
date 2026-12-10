// Local named pipes used by the camera feature (docs/protocol/foldlink.md, "Local pipes"):
//   * SecurePipe: creates a pipe instance with an explicit DACL, PIPE_REJECT_REMOTE_CLIENTS and (for the first
//     instance) FILE_FLAG_FIRST_PIPE_INSTANCE, so no other process can own the name before us.
//   * PipeFrames: the [kind 'J'|'B'][int32 LE length][payload] framing of the Take Photo pipe (FoldLink only reads
//     'J' frames from FoldImport; it writes preview JPEGs and photos up to 256 MiB as 'B').
//   * FramedWriter: one writer task per client; control messages are queued, preview frames are latest-only.
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace FoldLink;

static class SecurePipe
{
    public static string CurrentUserSid => WindowsIdentity.GetCurrent().User!.Value;

    /// Take Photo pipe: the current user only.
    public static string UserOnlySddl => $"D:P(A;;GA;;;{CurrentUserSid})";
    /// Webcam pipe: SYSTEM, LocalService (the Frame Server hosts the media source) read/write, the current user.
    /// LocalService gets 0x12019B = FILE_GENERIC_READ | FILE_GENERIC_WRITE without FILE_CREATE_PIPE_INSTANCE (0x4, part of
    /// GW), so no LocalService process can add its own server instances of the pipe.
    /// The owner is set explicitly to the current user: the media source checks the pipe owner before its hello.
    public static string WebcamSddl => $"O:{CurrentUserSid}D:P(A;;GA;;;SY)(A;;0x12019b;;;LS)(A;;GA;;;{CurrentUserSid})";

    const uint PIPE_ACCESS_DUPLEX = 0x3, FILE_FLAG_OVERLAPPED = 0x40000000, FILE_FLAG_FIRST_PIPE_INSTANCE = 0x00080000;
    const uint PIPE_TYPE_BYTE = 0, PIPE_READMODE_BYTE = 0, PIPE_WAIT = 0, PIPE_REJECT_REMOTE_CLIENTS = 0x8;
    const uint PIPE_UNLIMITED_INSTANCES = 255;

    [StructLayout(LayoutKind.Sequential)]
    struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances, uint outBuf, uint inBuf, uint timeout, ref SECURITY_ATTRIBUTES sa);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr sd, IntPtr size);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);

    /// A new server instance of \\.\pipe\<name>. first = this must be the first instance (fails if anyone owns the name).
    public static NamedPipeServerStream Create(string name, string sddl, bool first, int outBuffer = 1 << 16)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out var sd, IntPtr.Zero)) throw new Win32Exception();
        try
        {
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = sd };
            var h = CreateNamedPipeW(@"\\.\pipe\" + name, PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | (first ? FILE_FLAG_FIRST_PIPE_INSTANCE : 0),
                                     PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                                     PIPE_UNLIMITED_INSTANCES, (uint)outBuffer, 4096, 0, ref sa);
            if (h.IsInvalid) { int err = Marshal.GetLastWin32Error(); h.Dispose(); throw new Win32Exception(err, $"CreateNamedPipe {name}: {new Win32Exception(err).Message}"); }
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, h);
        }
        finally { LocalFree(sd); }
    }

    /// Accept loop that always keeps one listening instance, so the name is never free for another process to take.
    /// onClient runs on a pool thread for each connected client and owns the stream. onAvailable(true) once we own the
    /// name, onAvailable(false) only when no instance of ours exists and a first instance can't be created (a squatter);
    /// reported on changes only, on a pool thread. A client that fails while connecting costs nothing: its instance is
    /// replaced (first:false, while the old one still holds the name) and the loop goes on.
    public static async Task Listen(string name, string sddl, Func<NamedPipeServerStream, Task> onClient, CancellationToken ct, Action<bool>? onAvailable = null)
    {
        NamedPipeServerStream? next = null;
        int serving = 0;                                        // connected instances (they keep the name ours)
        bool? reported = null;
        void Report(bool ok) { if (reported != ok) { reported = ok; onAvailable?.Invoke(ok); } }

        while (!ct.IsCancellationRequested)
        {
            if (next == null)
            {
                bool first = Volatile.Read(ref serving) == 0;   // no instance of ours left: the name must be free
                try { next = Create(name, sddl, first); Report(true); }
                catch (Exception e)
                {
                    Paths.Log($"pipe {name}: {e.Message}");
                    if (first) Report(false);
                    try { await Task.Delay(first ? 5000 : 1000, ct); } catch { break; }
                    continue;
                }
            }
            try { await next.WaitForConnectionAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                // this client went away while connecting (e.g. connect + close): replace the instance, keep the name
                Paths.Log($"pipe {name}: connect: {e.Message}");
                var broken = next; next = null;
                try { next = Create(name, sddl, false); } catch (Exception e2) { Paths.Log($"pipe {name}: {e2.Message}"); }
                try { broken.Dispose(); } catch { }
                continue;
            }
            var connected = next; next = null;                 // serve it first, so it can never leak
            Interlocked.Increment(ref serving);
            _ = Task.Run(async () =>
            {
                try { await onClient(connected); }
                catch (Exception e) { Paths.Log($"pipe {name}: client: {e.Message}"); }
                finally { try { connected.Dispose(); } catch { } Interlocked.Decrement(ref serving); }
            });
        }
        try { next?.Dispose(); } catch { }
    }
}

static class PipeFrames
{
    public const int MaxJson = 1 << 20, MaxBinary = 64 << 20;

    public static byte[] Json(JsonObject m) => Frame((byte)'J', Encoding.UTF8.GetBytes(m.ToJsonString()));
    /// The 5-byte head of a 'B' frame; write the payload right after it (no copy of big photos).
    public static byte[] BinaryHeader(int length)
    {
        var h = new byte[5];
        h[0] = (byte)'B';
        BitConverter.TryWriteBytes(h.AsSpan(1, 4), length);
        return h;
    }

    static byte[] Frame(byte kind, byte[] payload)
    {
        var f = new byte[5 + payload.Length];
        f[0] = kind;
        BitConverter.TryWriteBytes(f.AsSpan(1, 4), payload.Length);
        payload.CopyTo(f, 5);
        return f;
    }

    /// The next frame, or null at end of stream. Throws on a malformed frame.
    public static async Task<(char kind, byte[] payload)?> Read(Stream s, CancellationToken ct = default, int maxBinary = MaxBinary)
    {
        var head = new byte[5];
        if (!await ReadAll(s, head, ct)) return null;
        char kind = (char)head[0];
        int len = BitConverter.ToInt32(head, 1);
        if ((kind != 'J' && kind != 'B') || len < 0 || len > (kind == 'J' ? MaxJson : maxBinary)) throw new InvalidDataException($"bad frame {kind} {len}");
        var data = new byte[len];
        if (!await ReadAll(s, data, ct)) return null;
        return (kind, data);
    }

    public static async Task<bool> ReadAll(Stream s, byte[] buf, CancellationToken ct = default)
    {
        int off = 0;
        while (off < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(off), ct);
            if (n == 0) return false;
            off += n;
        }
        return true;
    }
}

/// Writes frames to one pipe client from a single task. Control messages (state, photo) are queued in order; preview
/// frames keep only the newest (a slow client never makes FoldLink buffer video).
sealed class FramedWriter
{
    readonly Stream _s;
    readonly Queue<(byte[][] parts, bool photo)> _queue = new();
    byte[][]? _latestFrame;
    readonly SemaphoreSlim _signal = new(0);
    bool _closed, _closeWhenDrained, _photoQueued;
    public event Action? Failed;

    public FramedWriter(Stream s) { _s = s; _ = Task.Run(Loop); }

    public void Send(params byte[][] parts) { lock (_queue) { if (_closed) return; _queue.Enqueue((parts, false)); } _signal.Release(); }
    /// A photo (up to 256 MiB): at most one queued per client; false = dropped because one is still being written.
    public bool SendPhoto(params byte[][] parts)
    {
        lock (_queue) { if (_closed || _photoQueued) return false; _photoQueued = true; _queue.Enqueue((parts, true)); }
        _signal.Release();
        return true;
    }
    public void SendLatest(params byte[][] parts) { lock (_queue) { if (_closed) return; _latestFrame = parts; } _signal.Release(); }
    /// Write what is queued, then close the stream.
    public void CloseAfterFlush() { lock (_queue) _closeWhenDrained = true; _signal.Release(); }

    async Task Loop()
    {
        try
        {
            while (true)
            {
                await _signal.WaitAsync();
                while (true)
                {
                    byte[][]? item; bool photo = false;
                    lock (_queue)
                    {
                        if (_queue.Count > 0) (item, photo) = _queue.Dequeue();
                        else { item = _latestFrame; _latestFrame = null; }
                        if (item == null && _closeWhenDrained) { _closed = true; }
                    }
                    if (item == null) break;
                    foreach (var p in item) await _s.WriteAsync(p);
                    await _s.FlushAsync();
                    if (photo) lock (_queue) _photoQueued = false;
                }
                lock (_queue) if (_closed) break;
            }
        }
        catch (Exception) { Failed?.Invoke(); }
        finally
        {
            lock (_queue) _closed = true;
            try { _s.Dispose(); } catch { }
        }
    }
}
