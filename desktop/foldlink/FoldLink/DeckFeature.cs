// Control Deck (deck.*): the Fold's full-screen remote for this PC. Now Playing, volume, WacOS actions, the owner's
// shortcuts from deck.json, and a trackpad + keyboard. Protocol and security model: docs/protocol/foldlink.md.
//   * Commands run only from the PC catalogue (DeckCatalogue), by id. The phone may also open http(s) links, send
//     WacOS actions from a fixed list, media/volume, and mouse/keyboard input.
//   * "Allow Fold to control mouse and keyboard" (tray, persisted in deck.json) refuses all input when off.
//   * Typed text is never logged (only its length). Pointer moves and key presses aren't logged at all.
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace FoldLink;

sealed class DeckFeature : IFeature
{
    public IReadOnlyCollection<string> Types => DeckProtocol.Types;

    FeatureHost _host = null!;
    DeckCatalogue _cat = new();
    DeckMedia _media = null!;
    DeckVolume _volume = null!;
    readonly ToolStripMenuItem _allow = new("Allow Fold to control mouse and keyboard");
    bool _open;
    readonly Accumulator _ax = new(), _ay = new(), _wx = new(), _wy = new();
    (int x, int y) _lastTarget; long _lastMoveAt;
    int _movesSinceRead;
    IntPtr _lastForeground; readonly HashSet<IntPtr> _warned = new();
    readonly HeldButtons _held = new();
    readonly System.Windows.Forms.Timer _heldTimeout = new() { Interval = 10_000 };   // phone went quiet mid-drag
    List<DeckMonitor>? _monitors;                       // cached; dropped when the display layout changes

    static string CataloguePath => Paths.File("deck.json");

    public void Attach(FeatureHost host)
    {
        _host = host;
        _media = new DeckMedia(host.Ui, host.Send);
        _volume = new DeckVolume(host.Send);
        _allow.Click += (_, _) => SetAllowInput(!_cat.AllowInput);
        _heldTimeout.Tick += (_, _) => ReleaseHeld();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => host.Ui.BeginInvoke(() => _monitors = null);
        Reload(false);
    }

    public IEnumerable<ToolStripItem> MenuItems()
    {
        var deck = new ToolStripMenuItem("Control Deck");
        deck.DropDownItems.Add(_allow);
        deck.DropDownItems.Add(new ToolStripSeparator());
        deck.DropDownItems.Add(new ToolStripMenuItem("Edit Shortcuts...", null, (_, _) => EditCatalogue()));
        deck.DropDownItems.Add(new ToolStripMenuItem("Reload Shortcuts", null, (_, _) => Reload(true)));
        return new ToolStripItem[] { deck };
    }

    /// [panel] the "Control Deck" tile (mouse and keyboard from the Fold) and "Edit Deck Shortcuts".
    public PanelModule? Panel()
    {
        var m = new PanelModule();
        m.Toggles.Add(new PanelToggle
        {
            Order = 30, Glyph = PanelGlyph.Mouse, Title = "Control Deck",
            Status = () => !_cat.AllowInput ? "Input off" : _open ? "Open · input on" : "Input allowed",
            On = () => _cat.AllowInput,
            Click = () => SetAllowInput(!_cat.AllowInput),
            Tip = () => _cat.AllowInput ? "The Fold may control this PC's mouse and keyboard (click to turn off)"
                                        : "Allow Fold to control mouse and keyboard",
        });
        m.Settings.Add(new PanelAction { Order = 30, Glyph = PanelGlyph.Edit, Title = "Edit Deck Shortcuts…", Click = EditCatalogue,
                                         Tip = () => "Open deck.json in Notepad" });
        return m;
    }

    public void OnDisconnected() => Close();

    public async void OnMessage(JsonObject m)
    {
        string t = DeckProtocol.Str(m, "t") ?? "";
        if (_held.Count > 0) { _heldTimeout.Stop(); _heldTimeout.Start(); }
        try
        {
            if (DeckProtocol.InputTypes.Contains(t) && !_cat.AllowInput)
            {
                Error(t, "Mouse and keyboard control is turned off on the PC (FoldLink > Control Deck)");
                return;
            }
            if (await Handle(t, m) is string err) Error(t, err);
        }
        catch (Exception e)
        {
            Paths.Log($"deck: {t} failed: {e.Message}");
            Error(t, "Failed on the PC");
        }
    }

    /// null = done, else the deck.error text.
    async Task<string?> Handle(string t, JsonObject m)
    {
        string? err;
        switch (t)
        {
            case "deck.open":
                _open = true;
                _host.NotifyPanel();   // [panel]
                _ax.Reset(); _ay.Reset(); _wx.Reset(); _wy.Reset();
                _monitors = null;
                Paths.Log("deck: opened");
                await SendConfig();
                if (!_open) return null;                     // closed while we were sending
                _volume.Start();
                await _media.Start();
                return null;
            case "deck.close":
                Close();
                return null;
            case "deck.media":
                if ((err = DeckProtocol.Media(m, out var mediaAction)) != null) return err;
                Paths.Log("deck: media " + mediaAction);
                return await _media.Command(mediaAction);
            case "deck.volume":
                if ((err = DeckProtocol.Volume(m, out var level, out var mute, out var step)) != null) return err;
                return _volume.Apply(level, mute, step);
            case "deck.wacos":
                if ((err = DeckProtocol.WacOS(m, out var action, out bool clip, out int? display)) != null) return err;
                return WacOS(action, clip, display);
            case "deck.run":
                if ((err = DeckProtocol.Run(m, out var id)) != null) return err;
                return _cat.Find(id) is { } item ? Run(item) : "Not in the PC's shortcut list";
            case "deck.url":
                if ((err = DeckProtocol.Url(m, out var uri)) != null) return err;
                Paths.Log("deck: open link on " + uri!.Host);
                return Open(uri.AbsoluteUri);
            case "deck.keys":
                if ((err = DeckProtocol.Keys(m, out var combo)) != null) return err;
                return Input(DeckInput.Chord(combo));
            case "deck.key":
                if ((err = DeckProtocol.Key(m, out var keys)) != null) return err;
                return Input(DeckInput.Chord(keys));
            case "deck.text":
                if ((err = DeckProtocol.Text(m, out var text)) != null) return err;
                Paths.Log($"deck: text, {text.Length} characters");
                return Input(DeckInput.Text(text));
            case "deck.mouse":
                if ((err = DeckProtocol.Mouse(m, out double dx, out double dy)) != null) return err;
                Move(dx, dy);
                return null;
            case "deck.click":
                if ((err = DeckProtocol.Click(m, out var button, out var clickAction, out int count)) != null) return err;
                _held.Track(button, clickAction);
                if (_held.Count > 0) { _heldTimeout.Stop(); _heldTimeout.Start(); }
                return Input(DeckInput.Click(button, clickAction, count));
            case "deck.scroll":
                if ((err = DeckProtocol.Scroll(m, out double sx, out double sy)) != null) return err;
                return Input(DeckInput.Wheel(_wx.Take(sx), _wy.Take(sy)));
        }
        return "unknown message";
    }

    void ReleaseHeld()
    {
        _heldTimeout.Stop();
        if (_held.Count > 0) DeckNative.Send(_held.Release());
    }

    List<DeckMonitor> Monitors() => _monitors ??= DeckNative.Monitors();

    void Close()
    {
        ReleaseHeld();                                       // also on disconnect, even if the deck never opened
        if (!_open) return;
        _open = false;
        _host.NotifyPanel();   // [panel]
        _media.Stop();
        _volume.Stop();
        Paths.Log("deck: closed");
    }

    Task<bool> SendConfig()
    {
        var items = new JsonArray();
        foreach (var i in _cat.Items)
        {
            var o = new JsonObject { ["id"] = i.Id, ["name"] = i.Name, ["kind"] = i.Kind };
            if (i.Icon != null) o["icon"] = i.Icon;
            items.Add(o);
        }
        var mons = new JsonArray();
        int n = 0;
        foreach (var mon in Monitors())
            mons.Add(new JsonObject
            {
                ["index"] = n++, ["name"] = mon.Name, ["primary"] = mon.Primary,
                ["w"] = mon.Bounds.Right - mon.Bounds.Left, ["h"] = mon.Bounds.Bottom - mon.Bounds.Top,
            });
        return _host.Send(new JsonObject
        {
            ["t"] = "deck.config", ["items"] = items, ["allowInput"] = _cat.AllowInput, ["monitors"] = mons, ["wacos"] = DeckWacOS.Running,
        });
    }

    void Error(string forType, string text) => _ = _host.Send(new JsonObject { ["t"] = "deck.error", ["for"] = forType, ["text"] = text });
    void Notice(string text) => _ = _host.Send(new JsonObject { ["t"] = "deck.notice", ["text"] = text });

    // ---------------------------------------------------------------- input
    string? Input(INPUT[] inputs)
    {
        WarnIfElevated();
        return DeckNative.Send(inputs) ? null : "Windows refused the input";
    }

    /// Relative move per the multi-monitor rule (DeckInput.MoveTarget), sent as one absolute virtual-desktop move so
    /// Windows doesn't apply its own pointer acceleration on top of the phone's.
    void Move(double dx, double dy)
    {
        int ix = _ax.Take(dx), iy = _ay.Take(dy);
        if (ix == 0 && iy == 0) return;
        long now = Environment.TickCount64;
        // moves come at up to 120 Hz and Windows applies SendInput asynchronously: right after our own move, build on
        // where we sent the pointer rather than a cursor position that may not have caught up yet (but resync every
        // 10th move, so a real mouse used at the same time isn't ignored for long)
        bool chain = now - _lastMoveAt < 60 && ++_movesSinceRead < 10;
        if (!chain) _movesSinceRead = 0;
        var (bx, by) = chain ? _lastTarget : DeckNative.Cursor();
        var (tx, ty) = DeckInput.MoveTarget(bx, by, ix, iy, Monitors().Select(mon => mon.Bounds).ToList());
        var (nx, ny) = DeckInput.Normalise(tx, ty, DeckNative.VirtualScreen());
        DeckNative.Send(new[] { DeckInput.Move(nx, ny) });
        _lastTarget = (tx, ty); _lastMoveAt = now;
    }

    /// UIPI notice (see DeckNative.cs): once per foreground window that runs above FoldLink's integrity level.
    void WarnIfElevated()
    {
        var fg = DeckNative.Foreground();
        if (fg == _lastForeground) return;
        _lastForeground = fg;
        if (_warned.Contains(fg) || !DeckNative.BlocksInput(fg)) return;
        if (_warned.Count > 256) _warned.Clear();
        _warned.Add(fg);
        Notice("The window in front is running as administrator. Windows blocks mouse and keyboard input to it from FoldLink.");
    }

    // ---------------------------------------------------------------- WacOS
    string? WacOS(string action, bool clip, int? display)
    {
        if (display != null && !_cat.AllowInput)
            Notice("Mouse control is off on the PC, so the pointer was not moved to the chosen display.");
        else if (display is int d)
        {
            // Spotlight (and Launchpad in the Tahoe look) open on the pointer's monitor
            var mons = Monitors();
            if (d >= mons.Count) return "No such display";
            var b = mons[d].Bounds;
            DeckNative.SetCursor((b.Left + b.Right) / 2, (b.Top + b.Bottom) / 2);
        }
        Paths.Log("deck: WacOS " + action);
        string? err = DeckWacOS.Send(action, clip, _host.Ui.Handle);
        if (err != "not running") return err;
        // WacOS not running: the plain Windows equivalents where there is one
        string? combo = action == "desktop" ? "win+d" : action.StartsWith("shot.") ? "win+shift+s" : null;
        if (combo == null) return "WacOS is not running";
        if (!_cat.AllowInput) return "WacOS is not running (and keyboard control is off)";
        DeckInput.TryParseCombo(combo, out var keys);
        return Input(DeckInput.Chord(keys));
    }

    // ---------------------------------------------------------------- catalogue
    string? Run(DeckItem item)
    {
        Paths.Log($"deck: run {item.Id} ({item.Kind})");
        switch (item.Kind)
        {
            case "keys":
                if (!_cat.AllowInput) return "Mouse and keyboard control is turned off on the PC";
                DeckInput.TryParseCombo(item.Target, out var keys);
                return Input(DeckInput.Chord(keys));
            case "url":
                return DeckCatalogue.IsAllowedUrl(item.Target, true, out var uri) ? Open(uri!.AbsoluteUri) : "Not a valid link";
            case "folder":
                string dir = Environment.ExpandEnvironmentVariables(item.Target);
                return Directory.Exists(dir) ? Open(dir) : "Folder not found";
            default:   // app, command
                var psi = new ProcessStartInfo(Environment.ExpandEnvironmentVariables(item.Target), Environment.ExpandEnvironmentVariables(item.Args ?? ""))
                {
                    UseShellExecute = true,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    WindowStyle = item.Window switch
                    {
                        "minimized" => ProcessWindowStyle.Minimized, "maximized" => ProcessWindowStyle.Maximized,
                        "hidden" => ProcessWindowStyle.Hidden, _ => ProcessWindowStyle.Normal,
                    },
                };
                return Start(psi);
        }
    }

    static string? Open(string target) => Start(new ProcessStartInfo(target) { UseShellExecute = true });

    static string? Start(ProcessStartInfo psi)
    {
        try { Process.Start(psi)?.Dispose(); return null; }
        catch (Exception e) { Paths.Log("deck: start failed: " + e.Message); return "Could not open it on the PC"; }   // details stay in the log
    }

    void Reload(bool tellOwner)
    {
        _cat = DeckCatalogue.Load(CataloguePath);
        foreach (var p in _cat.Problems) Paths.Log("deck.json: " + p);
        Paths.Log($"deck: {_cat.Items.Count} shortcuts, input {(_cat.AllowInput ? "allowed" : "off")}");
        _allow.Checked = _cat.AllowInput;
        if (!_cat.AllowInput) ReleaseHeld();
        _host.NotifyPanel();   // [panel]
        if (tellOwner)
            _host.Icon.ShowBalloonTip(4000, "Control Deck", _cat.Problems.Count == 0
                ? $"{_cat.Items.Count} shortcuts loaded."
                : $"{_cat.Items.Count} shortcuts loaded, {_cat.Problems.Count} problem(s): {_cat.Problems[0]}", ToolTipIcon.Info);
        if (_open) _ = SendConfig();
    }

    void SetAllowInput(bool on)
    {
        try
        {
            string path = CataloguePath;
            string text = File.Exists(path) ? File.ReadAllText(path) : DeckCatalogue.DefaultText;
            File.WriteAllText(path, DeckCatalogue.SetAllowInput(text, on));
        }
        catch (Exception e) { Paths.Log("deck: could not save allowInput: " + e.Message); }
        Reload(false);
    }

    void EditCatalogue()
    {
        if (!File.Exists(CataloguePath)) Reload(false);      // creates it with the defaults
        Start(new ProcessStartInfo("notepad.exe", $"\"{CataloguePath}\"") { UseShellExecute = true });
    }
}
