// Item #11 Universal remote: the PC's media sources.
//   PcMedia      Windows Global System Media Transport Controls (GSMTC): the system's current media session
//                (what the Windows volume flyout shows), its metadata/art and transport commands.
//   SystemVolume master volume/mute of the default render endpoint (Core Audio IAudioEndpointVolume, hand-written COM
//                interop; vtable order checked against endpointvolume.h / mmdeviceapi.h of the Windows 10 SDK).
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Media.Control;

namespace FoldLink;

sealed class PcMedia
{
    GlobalSystemMediaTransportControlsSessionManager? _mgr;
    GlobalSystemMediaTransportControlsSession? _session;
    (string key, string art) _artCache = ("", "");

    /// Something changed (raised on a thread-pool thread).
    public event Action? Changed;

    public bool Ready => _mgr != null;

    public async Task InitAsync()
    {
        _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _mgr.CurrentSessionChanged += (_, _) => Hook();
        _mgr.SessionsChanged += (_, _) => Hook();
        Hook();
    }

    readonly object _hookLock = new();

    /// CurrentSessionChanged and SessionsChanged can fire together on different threads: read + swap under a lock.
    void Hook()
    {
        lock (_hookLock)
        {
            var s = _mgr?.GetCurrentSession();
            var old = _session;
            if (!ReferenceEquals(old, s))
            {
                if (old != null) { old.MediaPropertiesChanged -= OnProps; old.PlaybackInfoChanged -= OnPlayback; }
                if (s != null) { s.MediaPropertiesChanged += OnProps; s.PlaybackInfoChanged += OnPlayback; }
                _session = s;
            }
        }
        Changed?.Invoke();
    }

    void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => Changed?.Invoke();
    void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => Changed?.Invoke();

    public sealed record Info(bool Active, string App, string Title, string Artist, string Album, bool Playing, string Art);

    /// Read-only snapshot of the current session (art = base64 JPEG <= 160 px, "" if none).
    public async Task<Info> ReadAsync()
    {
        var s = _mgr?.GetCurrentSession();
        if (s == null) return new Info(false, "", "", "", "", false, "");
        string app = MediaModel.AppName(s.SourceAppUserModelId);
        bool playing = s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        GlobalSystemMediaTransportControlsSessionMediaProperties? p = null;
        try { p = await s.TryGetMediaPropertiesAsync(); } catch (Exception e) { Paths.Log("media: properties: " + e.Message); }
        string title = p?.Title ?? "", artist = p?.Artist ?? "", album = p?.AlbumTitle ?? "";
        if (artist.Length == 0) artist = p?.AlbumArtist ?? "";
        string key = $"{s.SourceAppUserModelId}\0{title}\0{artist}\0{album}";
        string art = _artCache.key == key ? _artCache.art : "";
        if (_artCache.key != key && p?.Thumbnail != null)
        {
            try
            {
                using var ras = await p.Thumbnail.OpenReadAsync();
                using var st = ras.AsStreamForRead();
                art = Jpeg(st);
            }
            catch (Exception e) { Paths.Log("media: thumbnail: " + e.Message); }
        }
        if (art.Length > 0) _artCache = (key, art);   // metadata often arrives before the thumbnail: retry until there is art
        return new Info(true, app, title, artist, album, playing, art);
    }

    /// Transport command on the current session. Without one nothing happens (the phone sees active=false). No
    /// injected media keys: synthetic input would reset GetLastInputInfo, which desk mode uses for presence.
    public async Task Command(string action)
    {
        var s = _mgr?.GetCurrentSession();
        if (s == null) { Paths.Log($"media: {action}: no media session on the PC"); return; }
        bool ok = action switch
        {
            "toggle" => await s.TryTogglePlayPauseAsync(),
            "play" => await s.TryPlayAsync(),
            "pause" => await s.TryPauseAsync(),
            "next" => await s.TrySkipNextAsync(),
            "prev" => await s.TrySkipPreviousAsync(),
            _ => false,
        };
        if (!ok) Paths.Log($"media: {action} refused by {s.SourceAppUserModelId}");
    }

    /// Decode, fit into 160 x 160, JPEG quality 80, base64. "" on failure.
    public static string Jpeg(Stream src)
    {
        using var img = Image.FromStream(src);
        if (img.Width < 1 || img.Height < 1) return "";
        double scale = Math.Min(1.0, 160.0 / Math.Max(img.Width, img.Height));
        int w = Math.Max(1, (int)Math.Round(img.Width * scale)), h = Math.Max(1, (int)Math.Round(img.Height * scale));
        using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Black);
            g.DrawImage(img, 0, 0, w, h);
        }
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ps = new EncoderParameters(1);
        ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
        using var ms = new MemoryStream();
        bmp.Save(ms, codec, ps);
        return Convert.ToBase64String(ms.ToArray());
    }
}

/// Master volume (0-100) and mute of the default playback device. Each call opens the current default endpoint, so a
/// device switch (headphones, monitor speakers) is followed automatically.
static class SystemVolume
{
    public static (int level, bool muted)? Read()
    {
        try
        {
            return With(v =>
            {
                Check(v.GetMasterVolumeLevelScalar(out float f));
                Check(v.GetMute(out bool m));
                return ((int)Math.Round(f * 100), m);
            });
        }
        catch (Exception e) { Paths.Log("volume read: " + e.Message); return null; }
    }

    public static bool SetLevel(int level)
    {
        try { return With(v => { var ctx = Guid.Empty; Check(v.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 100) / 100f, ref ctx)); return true; }) ?? false; }
        catch (Exception e) { Paths.Log("volume set: " + e.Message); return false; }
    }

    public static bool SetMute(bool mute)
    {
        try { return With(v => { var ctx = Guid.Empty; Check(v.SetMute(mute, ref ctx)); return true; }) ?? false; }
        catch (Exception e) { Paths.Log("mute set: " + e.Message); return false; }
    }

    static T? With<T>(Func<IAudioEndpointVolume, T> f) where T : struct
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        IMMDevice? dev = null; object? o = null;
        try
        {
            // eRender = 0, eMultimedia = 1; E_NOTFOUND when there is no playback device
            if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            Check(dev.Activate(ref iid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out o));
            return f((IAudioEndpointVolume)o);
        }
        finally
        {
            if (o != null) Marshal.ReleaseComObject(o);
            if (dev != null) Marshal.ReleaseComObject(dev);
            Marshal.ReleaseComObject(en);
        }
    }

    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
