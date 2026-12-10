// Control Deck "Now Playing": the PC's current media session through Windows' Global System Media Transport Controls
// (the same source as the Windows volume flyout: Spotify, browsers, Media Player...). While the deck is open, session,
// track and play/pause changes are pushed as deck.media.state; the album art goes along only when it changed.
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace FoldLink;

sealed class DeckMedia : IDisposable
{
    const int MaxArt = 64 * 1024;
    readonly Control _ui;
    readonly Func<JsonObject, Task<bool>> _send;
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 150 };   // events come in bursts
    readonly Dictionary<string, string> _appNames = new();
    Manager? _mgr;
    Session? _session;
    bool _open, _busy, _again;
    string? _artHash;                                        // what the phone has ("" = no art)

    public DeckMedia(Control ui, Func<JsonObject, Task<bool>> send)
    {
        _ui = ui; _send = send;
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = Push(); };
    }

    public async Task Start()
    {
        _open = true; _artHash = null;
        var m = await Manager();
        if (!_open) return;                                  // deck closed while we waited
        if (m == null) { await _send(new JsonObject { ["t"] = "deck.media.state", ["has"] = false }); return; }
        m.CurrentSessionChanged -= OnSessionChanged;
        m.CurrentSessionChanged += OnSessionChanged;
        Watch(m.GetCurrentSession());
        await Push();
    }

    public void Stop()
    {
        _open = false;
        _debounce.Stop();
        if (_mgr != null) _mgr.CurrentSessionChanged -= OnSessionChanged;
        Watch(null);
    }

    public void Dispose() { Stop(); _debounce.Dispose(); }

    /// deck.media; null = done, else the error text.
    public async Task<string?> Command(string action)
    {
        var s = (await Manager())?.GetCurrentSession();
        if (s == null) return "Nothing is playing on the PC";
        bool ok = action switch
        {
            "play" => await s.TryPlayAsync(),
            "pause" => await s.TryPauseAsync(),
            "next" => await s.TrySkipNextAsync(),
            "prev" => await s.TrySkipPreviousAsync(),
            _ => await s.TryTogglePlayPauseAsync(),
        };
        return ok ? null : "The player did not accept " + action;
    }

    async Task<Manager?> Manager()
    {
        try { return _mgr ??= await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
        catch (Exception e) { Paths.Log("deck: media controls unavailable: " + e.Message); return null; }
    }

    void Watch(Session? s)
    {
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnChanged;
            _session.PlaybackInfoChanged -= OnChanged;
        }
        _session = s;
        if (s != null)
        {
            s.MediaPropertiesChanged += OnChanged;
            s.PlaybackInfoChanged += OnChanged;
        }
    }

    // WinRT events arrive on worker threads
    void OnSessionChanged(Manager m, CurrentSessionChangedEventArgs _) => _ui.BeginInvoke(() =>
    {
        if (!_open) return;
        Watch(m.GetCurrentSession());
        Schedule();
    });
    void OnChanged(Session s, object _) => _ui.BeginInvoke(Schedule);

    void Schedule() { if (_open) { _debounce.Stop(); _debounce.Start(); } }

    async Task Push()
    {
        if (!_open) return;
        if (_busy) { _again = true; return; }
        _busy = true;
        try
        {
            do { _again = false; await _send(await State()); } while (_again && _open);
        }
        catch (Exception e) { Paths.Log("deck: media state failed: " + e.Message); }
        finally { _busy = false; }
    }

    async Task<JsonObject> State()
    {
        var m = new JsonObject { ["t"] = "deck.media.state", ["has"] = false };
        var s = _mgr?.GetCurrentSession();
        if (s == null) { ArtInto(m, null); return m; }
        var props = await s.TryGetMediaPropertiesAsync();
        var pb = s.GetPlaybackInfo();
        m["has"] = true;
        m["title"] = props?.Title ?? "";
        m["artist"] = props?.Artist ?? "";
        m["app"] = AppName(s.SourceAppUserModelId ?? "");
        m["playing"] = pb?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        m["canPrev"] = pb?.Controls?.IsPreviousEnabled ?? false;
        m["canNext"] = pb?.Controls?.IsNextEnabled ?? false;
        byte[]? art = null;
        if (props?.Thumbnail != null)
        {
            try
            {
                using var ras = await props.Thumbnail.OpenReadAsync();
                using var st = ras.AsStreamForRead();
                using var ms = new MemoryStream();
                await st.CopyToAsync(ms);
                byte[] raw = ms.ToArray();
                art = await Task.Run(() => Shrink(raw));     // decoding and scaling stay off the UI thread
            }
            catch { }
        }
        ArtInto(m, art);
        return m;
    }

    /// "art" only when it differs from what the phone has: base64, or "" when the art went away.
    void ArtInto(JsonObject m, byte[]? art)
    {
        string hash = art == null ? "" : Convert.ToHexString(SHA256.HashData(art));
        if (hash == _artHash) return;
        _artHash = hash;
        m["art"] = art == null ? "" : Convert.ToBase64String(art);
    }

    /// The thumbnail as-is when it is a JPEG/PNG of at most 640 px and 64 KB, else a JPEG scaled down until it fits.
    static byte[]? Shrink(byte[] img)
    {
        bool known = img.Length > 4 && (img[0] == 0xFF && img[1] == 0xD8 || img[0] == 0x89 && img[1] == 0x50);
        using var src = Image.FromStream(new MemoryStream(img));   // always decoded: the phone gets no surprise sizes
        if (known && img.Length <= MaxArt && Math.Max(src.Width, src.Height) <= 640) return img;
        foreach (var (side, quality) in new[] { (320, 85L), (240, 75L), (160, 70L) })
        {
            float k = Math.Min(1f, (float)side / Math.Max(src.Width, src.Height));
            using var bmp = new Bitmap(src, Math.Max(1, (int)(src.Width * k)), Math.Max(1, (int)(src.Height * k)));
            using var ms = new MemoryStream();
            var enc = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            bmp.Save(ms, enc, ep);
            if (ms.Length <= MaxArt) return ms.ToArray();
        }
        return null;
    }

    /// "Spotify.exe" -> "Spotify"; packaged apps by their display name.
    string AppName(string aumid)
    {
        if (_appNames.TryGetValue(aumid, out var n)) return n;
        try { n = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(aumid).DisplayInfo.DisplayName; } catch { n = null; }
        if (string.IsNullOrEmpty(n))
        {
            n = aumid.Contains('!') ? aumid[(aumid.LastIndexOf('!') + 1)..] : Path.GetFileNameWithoutExtension(aumid);
            if (n.Length > 0) n = char.ToUpperInvariant(n[0]) + n[1..];
        }
        return _appNames[aumid] = n;
    }
}
