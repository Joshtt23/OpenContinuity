// Item #11 Universal remote (prefix "media.", docs/protocol/foldlink.md).
//   PC -> phone: what plays on the PC (GSMTC current session) + master volume/mute, media.pc.state, on change and on
//                connect; the phone controls it with media.pc.cmd / media.pc.vol.
//   phone -> PC: what plays on the Fold (media.fold.state), shown in the tray submenu "Fold Media" with Play/Pause,
//                Next, Previous and a volume slider (media.fold.cmd / media.fold.vol).
using System.Text.Json.Nodes;

namespace FoldLink;

sealed class MediaFeature : IFeature
{
    public IReadOnlyCollection<string> Types { get; } = new[] { "media.fold.state", "media.pc.get", "media.pc.cmd", "media.pc.vol" };

    FeatureHost? _host;
    readonly PcMedia _pc = new();
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 1000 };     // volume has no cheap event here
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 250 };
    readonly System.Windows.Forms.Timer _volSend = new() { Interval = 120 };
    MediaModel.PcState? _sent; string? _artSent; (int, bool)? _lastVol;
    bool _force, _sending, _again;
    MediaModel.FoldState? _fold;
    DateTime _sliderTouched;

    // "Fold Media" submenu
    readonly ToolStripMenuItem _menu = new("Fold Media");
    readonly ToolStripMenuItem _line = new() { Enabled = false };
    readonly ToolStripMenuItem _app = new() { Enabled = false };
    readonly ToolStripMenuItem _hint = new("Grant notification access on the Fold") { Enabled = false, Visible = false };
    readonly ToolStripMenuItem _playPause = new("Play");
    readonly ToolStripMenuItem _next = new("Next");
    readonly ToolStripMenuItem _prev = new("Previous");
    readonly ToolStripMenuItem _volLabel = new("Volume") { Enabled = false };
    readonly MenuSlider _slider = new() { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, SmallChange = 5, LargeChange = 10, AutoSize = false };
    readonly ToolStripControlHost _sliderHost;
    bool _updating;

    public MediaFeature()
    {
        _sliderHost = new ToolStripControlHost(_slider) { AutoSize = false };
    }

    public void Attach(FeatureHost host)
    {
        _host = host;
        _playPause.Click += (_, _) => FoldCmd("toggle");
        _next.Click += (_, _) => FoldCmd("next");
        _prev.Click += (_, _) => FoldCmd("prev");
        _slider.ValueChanged += (_, _) =>
        {
            if (_updating) return;
            _sliderTouched = DateTime.UtcNow;
            _volLabel.Text = $"Volume {_slider.Value}%";
            _volSend.Stop(); _volSend.Start();       // coalesce while dragging
        };
        _volSend.Tick += (_, _) => { _volSend.Stop(); _ = Send(new JsonObject { ["t"] = "media.fold.vol", ["level"] = _slider.Value }); };
        _menu.DropDownItems.AddRange(new ToolStripItem[]
        {
            _line, _app, _hint, new ToolStripSeparator(), _playPause, _next, _prev, new ToolStripSeparator(), _volLabel, _sliderHost,
        });
        _menu.DropDownOpening += (_, _) =>
        {
            // PerMonitorV2: the dropdown isn't on its monitor yet, so size for the monitor under the pointer (the
            // submenu opens next to it), then correct once shown. Absolute pixel sizes each time, so WinForms'
            // own DPI scaling of the hosted control can't compound.
            SizeSlider(MonitorDpi.UnderCursor());
            _ = Send(new JsonObject { ["t"] = "media.fold.get" });
        };
        _menu.DropDownOpened += (_, _) => SizeSlider(_menu.DropDown.DeviceDpi);

        _poll.Tick += (_, _) =>
        {
            var v = SystemVolume.Read();
            if (v != null && !Nullable.Equals(v, _lastVol)) { _lastVol = v; Schedule(false); }
        };
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = SendPcState(); };
        _pc.Changed += () => host.Ui.BeginInvoke(() => Schedule(false));
        _ = InitGsmtc();
        Refresh();
    }

    void SizeSlider(int dpi)
    {
        float scale = Math.Max(96, dpi) / 96f;
        var size = new Size((int)(200 * scale), (int)(32 * scale));
        if (_slider.Size != size) _slider.Size = size;
        if (_sliderHost.Size != size) _sliderHost.Size = size;
    }

    async Task InitGsmtc()
    {
        try { await _pc.InitAsync(); }
        catch (Exception e) { Paths.Log("media: GSMTC unavailable: " + e.Message); }
    }

    public IEnumerable<ToolStripItem>? MenuItems() => new ToolStripItem[] { _menu };

    // ---- [panel] Now Playing in the control panel: the same state and commands as the "Fold Media" submenu ----

    Image? _art; string _artKey = "";

    public PanelModule? Panel() => new()
    {
        Opened = () => { if (_host?.Connected == true) _ = Send(new JsonObject { ["t"] = "media.fold.get" }); },
        Media = new PanelMedia
        {
            State = PanelState,
            Command = FoldCmd,
            // through the menu slider: same coalesced media.fold.vol, and the submenu stays in step
            SetVolume = v => { if (_fold != null) _slider.Value = Math.Clamp(v, 0, 100); },
        },
    };

    PanelNowPlaying PanelState()
    {
        bool connected = _host?.Connected == true;
        var f = _fold;
        string idle = !connected ? "Fold not connected" : f == null ? "Waiting for the Fold…" : "Nothing playing on Fold";
        string? hint = f is { Access: false } ? "Grant notification access on the Fold" : null;
        if (!connected || f == null || !f.Active) return new PanelNowPlaying(false, false, "", "", "", false, 0, null, idle, hint);
        return new PanelNowPlaying(true, true, f.Title, f.Artist, f.App, f.Playing, _slider.Value, _art, idle, hint);
    }

    /// Decodes the Fold's artwork once per change (UI thread); the old image is disposed after the swap.
    void UpdateArt(string art)
    {
        if (art == _artKey) return;
        _artKey = art;
        Image? next = null;
        if (art.Length > 0)
        {
            try
            {
                using var ms = new MemoryStream(Convert.FromBase64String(art));
                using var img = Image.FromStream(ms);
                next = new Bitmap(img);
            }
            catch (Exception e) when (e is ArgumentException or FormatException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
            {
                Paths.Log("media: fold art not decoded: " + e.Message);
            }
        }
        var old = _art;
        _art = next;
        old?.Dispose();
    }

    public void OnConnected(string phone)
    {
        _sent = null; _artSent = null; _fold = null; _lastVol = SystemVolume.Read();
        _poll.Start();
        Schedule(true);
        Refresh();
    }

    public void OnDisconnected()
    {
        _poll.Stop(); _debounce.Stop(); _volSend.Stop();
        _fold = null; _sent = null; _artSent = null;
        Refresh();
    }

    public void OnMessage(JsonObject m)
    {
        switch (m["t"]?.GetValue<string>())
        {
            case "media.fold.state":
                _fold = MediaModel.ParseFoldState(m, _fold);
                Refresh();
                break;
            case "media.pc.get":
                Schedule(true);
                break;
            case "media.pc.cmd":
                if (MediaModel.ParseAction(m) is { } a) _ = PcCmd(a);
                break;
            case "media.pc.vol":
                if (MediaModel.ParseVol(m) is { } r)
                {
                    if (r.Mute is bool mute) SystemVolume.SetMute(mute);
                    if (MediaModel.TargetLevel(SystemVolume.Read()?.level ?? 0, r) is int level) SystemVolume.SetLevel(level);
                    _lastVol = SystemVolume.Read();
                    Schedule(false);
                }
                break;
        }
    }

    async Task PcCmd(string action)
    {
        try { await _pc.Command(action); } catch (Exception e) { Paths.Log($"media: {action}: {e.Message}"); }
        Schedule(false);
    }

    // ---- PC state -> phone ----

    void Schedule(bool force)
    {
        if (_host?.Connected != true) return;
        _force |= force;
        if (!_debounce.Enabled) _debounce.Start();
    }

    async Task SendPcState()
    {
        if (_sending) { _again = true; return; }
        _sending = true;
        try
        {
            do
            {
                _again = false;
                var info = _pc.Ready ? await _pc.ReadAsync() : new PcMedia.Info(false, "", "", "", "", false, "");
                var vol = SystemVolume.Read();
                var s = new MediaModel.PcState(info.Active, info.App, info.Title, info.Artist, info.Album, info.Playing,
                                               vol?.level ?? 0, vol?.muted ?? false);
                bool artChanged = info.Art != _artSent;
                if (!_force && !artChanged && s == _sent) continue;
                bool force = _force;
                if (await Send(MediaModel.PcStateJson(s, force || artChanged ? info.Art : null)))
                {
                    _sent = s; _artSent = info.Art; _force = false;
                }
            } while (_again);
        }
        catch (Exception e) { Paths.Log("media: pc state: " + e.Message); }
        finally { _sending = false; }
    }

    // ---- Fold menu ----

    void FoldCmd(string action) => _ = Send(new JsonObject { ["t"] = "media.fold.cmd", ["action"] = action });

    Task<bool> Send(JsonObject m) => _host?.Send(m) ?? Task.FromResult(false);

    void Refresh()
    {
        bool connected = _host?.Connected == true;
        _menu.Enabled = connected;
        var f = _fold;
        UpdateArt(f?.Art ?? "");   // [panel]
        if (!connected) { _line.Text = "Fold not connected"; _app.Visible = false; }
        else if (f == null) { _line.Text = "Waiting for the Fold…"; _app.Visible = false; }
        else if (!f.Active) { _line.Text = "Nothing playing on the Fold"; _app.Visible = false; }
        else
        {
            _line.Text = MediaModel.NowPlaying(f.Title, f.Artist) is { Length: > 0 } np ? np : "Playing";
            _app.Text = f.App.Replace("&", "&&");
            _app.Visible = f.App.Length > 0;
        }
        _hint.Visible = f is { Access: false };
        _playPause.Text = f?.Playing == true ? "Pause" : "Play";
        bool canControl = connected && f != null;
        _playPause.Enabled = _next.Enabled = _prev.Enabled = canControl;
        _slider.Enabled = canControl;
        if (f != null && (DateTime.UtcNow - _sliderTouched).TotalSeconds > 1.5)   // don't fight the user's drag
        {
            _updating = true;
            _slider.Value = Math.Clamp(f.Vol, 0, 100);
            _updating = false;
            _volLabel.Text = $"Volume {f.Vol}%";
        }
        else if (f == null) _volLabel.Text = "Volume";
    }
}

/// A TrackBar for a menu: the wheel only moves it while the pointer is over it (not anywhere over the open menu).
sealed class MenuSlider : TrackBar
{
    protected override void WndProc(ref Message m)
    {
        const int WM_MOUSEWHEEL = 0x020A;
        if (m.Msg == WM_MOUSEWHEEL && !ClientRectangle.Contains(PointToClient(Cursor.Position))) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }
}

/// DPI of the monitor under the pointer (Shcore GetDpiForMonitor, MDT_EFFECTIVE_DPI).
static class MonitorDpi
{
    public static int UnderCursor()
    {
        var p = Cursor.Position;
        IntPtr mon = MonitorFromPoint(new POINT { X = p.X, Y = p.Y }, 2 /* MONITOR_DEFAULTTONEAREST */);
        return mon != IntPtr.Zero && GetDpiForMonitor(mon, 0, out uint x, out _) == 0 && x > 0 ? (int)x : 96;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct POINT { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [System.Runtime.InteropServices.DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
