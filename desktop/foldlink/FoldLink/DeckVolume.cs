// Control Deck volume: the default output device's master volume and mute (Core Audio IAudioEndpointVolume). The
// endpoint is looked up on every call, so a change of default device (headphones plugged in) just works. While the
// deck is open, a 500 ms poll pushes changes made on the PC (keyboard keys, WacOS Control Center) to the phone.
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace FoldLink;

sealed class DeckVolume : IDisposable
{
    readonly Func<JsonObject, Task<bool>> _send;
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 500 };
    (int level, bool mute)? _last;

    public DeckVolume(Func<JsonObject, Task<bool>> send)
    {
        _send = send;
        _poll.Tick += (_, _) => Push(false);
    }

    public void Start() { _last = null; Push(true); _poll.Start(); }
    public void Stop() => _poll.Stop();
    public void Dispose() => _poll.Dispose();

    /// Applies deck.volume; null = done, else the error text.
    public string? Apply(int? level, bool? mute, int? step)
    {
        try
        {
            var ev = Endpoint();
            if (ev == null) return "No sound output device";
            try
            {
                var ctx = Guid.Empty;
                if (level != null || step != null)
                {
                    Check(ev.GetMasterVolumeLevelScalar(out float cur));
                    int target = Math.Clamp(level ?? (int)Math.Round(cur * 100) + step!.Value, 0, 100);
                    Check(ev.SetMasterVolumeLevelScalar(target / 100f, ref ctx));
                }
                if (mute != null) Check(ev.SetMute(mute.Value, ref ctx));
            }
            finally { Marshal.ReleaseComObject(ev); }
            Push(false);
            return null;
        }
        catch (Exception e) { Paths.Log("deck: volume change failed: " + e.Message); return "Volume change failed"; }
    }

    /// The current state, or null when there is no output device.
    public static (int level, bool mute)? Read()
    {
        try
        {
            var ev = Endpoint();
            if (ev == null) return null;
            try
            {
                Check(ev.GetMasterVolumeLevelScalar(out float v));
                Check(ev.GetMute(out bool m));
                return ((int)Math.Round(v * 100), m);
            }
            finally { Marshal.ReleaseComObject(ev); }
        }
        catch { return null; }
    }

    void Push(bool always)
    {
        var s = Read();
        if (s == null || (!always && s == _last)) return;
        _last = s;
        _ = _send(new JsonObject { ["t"] = "deck.volume.state", ["level"] = s.Value.level, ["mute"] = s.Value.mute });
    }

    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    static IAudioEndpointVolume? Endpoint()
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (en.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out var dev) != 0 || dev == null) return null;
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                return dev.Activate(ref iid, 0x17 /*CLSCTX_ALL*/, IntPtr.Zero, out var o) == 0 ? (IAudioEndpointVolume)o : null;
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(en); }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    // vtable order matters: every method up to GetMute is declared
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
