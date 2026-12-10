// FoldLink: the PC half of the Fold <-> PC continuity pair (ADR-0006). A tray item (WacOS shows it in the menu bar)
// with the Fold's battery, "Play Sound on Fold", and pairing. Transport and trust: Link.cs.
//   FoldLink.exe            run (one instance per user)
//   FoldLink.exe --pair     open the pairing window (starts FoldLink first if needed)
//   FoldLink.exe --ring     play / stop the sound on the Fold (for a hotkey)
//   FoldLink.exe --pair-link-file <path>   testing: also write the pairing link there (emulator via adb)
//   FoldLink.exe --pipe-selftest           test the WacOS pipe on a random pipe name and exit (no tray, no server)
//   FoldLink.exe --selftest-desk           print the desk-mode presence and check its logic (see DeskFeature.cs)
//   FoldLink.exe --selftest-media          print the media.* mapping checks, current media session and volume (read-only)
//   FoldLink.exe --send <file>...          Explorer's "Send to Fold" (forwarded to the running instance)
//   FoldLink.exe --selftest-transfer | --selftest-handoff   headless tests (SelfTests.cs; no mutex, no server)
//   FoldLink.exe --selftest-display        Fold Display: fake Apollo API + fake phone (DisplaySelfTest.cs; no mutex, loopback test port)
//   FoldLink.exe --panel-selftest          render the control panel with fake state to PNGs in %TEMP% (PanelSelfTest.cs)
// Left-click on the icon opens the control panel (ControlPanel.cs); right-click the classic menu.
using System.Drawing.Drawing2D;
using System.Text.Json.Nodes;
using QRCoder;

namespace FoldLink;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // before the single-instance mutex: runs beside a running FoldLink without touching it
        if (args.Contains("--pipe-selftest")) return PipeSelfTest.Run();
        if (args.Contains("--selftest-desk")) return DeskFeature.SelfTest();   // read-only: before the mutex, no server
        if (args.Contains("--selftest-media")) return MediaSelfTest.Run();   // headless, read-only: no mutex, no port
        if (args.Contains("--panel-selftest")) return PanelSelfTest.Run();   // [panel] headless PNGs: no mutex, no port
        if (SelfTests.Run(args) is int rc) return rc;
        using var single = new Mutex(true, @"Local\CustomGalaxy.FoldLink", out bool first);
        if (!first)
        {
            // already running: pass the request on
            if (SendToFoldFeature.Forward(args)) return 0;
            string? signal = args.Contains("--pair") ? "Pair" : args.Contains("--ring") ? "Ring" : null;
            if (signal != null) using (var e = EventWaitHandle.OpenExisting(@"Local\CustomGalaxy.FoldLink." + signal)) e.Set();
            return 0;
        }
        ApplicationConfiguration.Initialize();
        int i = Array.IndexOf(args, "--pair-link-file");
        Tray.PairLinkFile = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        Application.Run(new Tray(args.Contains("--pair") || Tray.PairLinkFile != null));
        return 0;
    }
}

sealed class Tray : ApplicationContext
{
    public static string? PairLinkFile;
    readonly LinkServer _link = new();
    readonly NotifyIcon _icon = new();
    readonly Control _ui = new();                       // marshals server events onto the UI thread
    readonly ToolStripMenuItem _status = new() { Enabled = false };
    readonly ToolStripMenuItem _ring = new("Play Sound on Fold");
    readonly ToolStripMenuItem _pair = new("Pair a Phone...");
    readonly ToolStripMenuItem _forget = new("Forget Paired Phones");
    readonly EventWaitHandle _pairSignal = new(false, EventResetMode.AutoReset, @"Local\CustomGalaxy.FoldLink.Pair");
    readonly EventWaitHandle _ringSignal = new(false, EventResetMode.AutoReset, @"Local\CustomGalaxy.FoldLink.Ring");
    PairForm? _pairForm;
    int? _battery; bool _charging; bool _ringing;
    // [panel] the left-click control panel
    ControlPanel? _panel;
    PanelSource _panelSource = null!;

    public Tray(bool pairNow)
    {
        _ui.CreateControl();
        _ring.Click += (_, _) => ToggleRing();
        _pair.Click += (_, _) => ShowPair();
        _forget.Click += (_, _) =>
        {
            if (MessageBox.Show("Forget every paired phone? They will need to scan the QR code again.", "FoldLink",
                                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK) _link.Devices.Clear();
        };
        var host = new FeatureHost { Link = _link, Ui = _ui, Icon = _icon };
        host.PanelChanged += RefreshPanel;   // [panel]
        foreach (var f in Features.All) f.Attach(host);
        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[] { _status, new ToolStripSeparator(), _ring });
        foreach (var f in Features.All) if (f.MenuItems() is { } items) menu.Items.AddRange(items.ToArray());
        menu.Items.AddRange(new ToolStripItem[] { new ToolStripSeparator(), _pair, _forget,
            new ToolStripSeparator(), new ToolStripMenuItem("Quit FoldLink", null, (_, _) => Quit()) });
        _icon.ContextMenuStrip = menu;   // right-click: the classic menu
        // [panel] left click: the control panel (ControlPanel.cs); features add their tiles through IFeature.Panel()
        var modules = new List<PanelModule> { CorePanel() };
        foreach (var f in Features.All) if (f.Panel() is { } pm) modules.Add(pm);
        _panelSource = new PanelSource { Header = PanelHeader, Pair = ShowPair, Modules = modules };
        _icon.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) TogglePanel(); };

        _link.Connected += name => _ui.BeginInvoke(() =>
        {
            if (name == null) { _battery = null; _ringing = false; foreach (var f in Features.All) f.OnDisconnected(); }
            else { _pairForm?.Paired(name); foreach (var f in Features.All) f.OnConnected(name); }
            Refresh();
        });
        _link.Message += m => _ui.BeginInvoke(() => { OnMessage(m); if (!HighRate(m)) RefreshPanel(); });
        _link.Binary += b => _ui.BeginInvoke(() => { foreach (var f in Features.All) f.OnBinary(b); });   // features NotifyPanel() if needed

        Refresh();
        _icon.Visible = true;
        _ = StartServer();

        // "FoldLink.exe --pair" from a second instance
        ThreadPool.RegisterWaitForSingleObject(_pairSignal, (_, _) => _ui.BeginInvoke(ShowPair), null, -1, false);
        ThreadPool.RegisterWaitForSingleObject(_ringSignal, (_, _) => _ui.BeginInvoke(ToggleRing), null, -1, false);
        if (pairNow || _link.Devices.Count == 0) _ui.BeginInvoke(ShowPair);
    }

    async void ToggleRing()
    {
        bool sent = await _link.Send(new JsonObject { ["t"] = _ringing ? "ring.stop" : "ring" });
        Paths.Log(sent ? (_ringing ? "ring stop sent" : "ring sent") : "ring: Fold not connected");
    }

    async Task StartServer()
    {
        try { await _link.StartAsync(); }
        catch (Exception e)
        {
            Paths.Log("server failed: " + e);
            _ui.BeginInvoke(() => MessageBox.Show($"FoldLink could not listen on port {LinkServer.Port}:\n{e.Message}", "FoldLink",
                                                  MessageBoxButtons.OK, MessageBoxIcon.Error));
        }
    }

    void OnMessage(JsonObject m)
    {
        switch (m["t"]?.GetValue<string>())
        {
            case "status":
                _battery = m["battery"]?.GetValue<int>();
                _charging = m["charging"]?.GetValue<bool>() ?? false;
                Paths.Log($"status {_battery}%{(_charging ? " charging" : "")}");
                break;
            case "ring.state":
                _ringing = m["on"]?.GetValue<bool>() ?? false;
                Paths.Log("ringing " + (_ringing ? "on" : "off"));
                break;
            default:
                string t = m["t"]?.GetValue<string>() ?? "";
                Features.All.FirstOrDefault(f => f.Types.Contains(t))?.OnMessage(m);
                return;
        }
        Refresh();
    }

    void Refresh()
    {
        string? phone = _link.PhoneName;
        string text = phone == null
            ? (_link.Devices.Count == 0 ? "No phone paired" : "Fold not connected")
            : _battery is int b ? $"{phone}: {b}%{(_charging ? ", charging" : "")}" : $"{phone}: connected";
        _status.Text = text;
        _icon.Text = text.Length > 63 ? text[..63] : text;
        _ring.Enabled = phone != null;
        _ring.Text = _ringing ? "Stop Sound on Fold" : "Play Sound on Fold";
        _forget.Enabled = _link.Devices.Count > 0;
        var old = _icon.Icon;
        _icon.Icon = BatteryIcon.Draw(phone != null ? _battery : null, _charging, phone != null);
        old?.Dispose();
        RefreshPanel();
    }

    // ---- [panel] the left-click control panel ----

    void TogglePanel()
    {
        if (_panel is { IsDisposed: false }) { _panel.Close(); return; }
        // the mouse-down on this very icon already closed the panel: that click means "close", not "open again"
        if (Environment.TickCount64 - ControlPanel.LastOutsideCloseAt < 1500) return;
        var panel = new ControlPanel(_panelSource, Cursor.Position, Monitors.Dark());
        panel.FormClosed += (_, _) => { if (_panel == panel) _panel = null; };
        _panel = panel;
        panel.Open();
    }

    void RefreshPanel() => _panel?.RefreshState();

    /// Camera frames and Control Deck input arrive many times a second and change nothing the panel shows.
    static bool HighRate(JsonObject m) =>
        m["t"] is JsonValue v && v.TryGetValue(out string? t) && (t == "camera.frame" || DeckProtocol.InputTypes.Contains(t));

    PanelHeader PanelHeader()
    {
        string? phone = _link.PhoneName;
        bool paired = _link.Devices.Count > 0;
        if (phone == null)
            return paired ? new PanelHeader(true, false, "Fold not connected", "Open CustomGalaxy Companion on the Fold", null, false)
                          : new PanelHeader(false, false, "No phone paired", "Link your Fold to this PC", null, false);
        var a = _link.PhoneAddress;
        if (a is { IsIPv4MappedToIPv6: true }) a = a.MapToIPv4();
        string line = a == null ? "Connected"
                    : System.Net.IPAddress.IsLoopback(a) ? "Connected through USB (adb)"
                    : $"Connected · {a}";
        return new PanelHeader(true, true, phone, line, _battery, _charging);
    }

    /// The tray's own tiles: Play Sound, and the settings list (pair, forget, quit).
    PanelModule CorePanel()
    {
        var m = new PanelModule();
        m.Toggles.Add(new PanelToggle
        {
            Order = 40, Glyph = PanelGlyph.Ring, Title = "Play Sound", Tint = PanelTheme.Orange,
            Status = () => _link.PhoneName == null ? "Not connected" : _ringing ? "Ringing…" : "Find your Fold",
            On = () => _ringing, Enabled = () => _link.PhoneName != null, Click = ToggleRing,
            Tip = () => _ringing ? "Stop the sound on the Fold" : "Play a sound on the Fold to find it (FoldLink.exe --ring)",
        });
        m.Settings.Add(new PanelAction { Order = 10, Glyph = PanelGlyph.Add, Title = "Pair a Phone…", Click = ShowPair,
                                         Tip = () => "Show the QR code to pair a phone" });
        m.Settings.Add(new PanelAction { Order = 20, Glyph = PanelGlyph.Delete, Title = "Forget Paired Phones", Click = () => _forget.PerformClick(),
                                         Enabled = () => _link.Devices.Count > 0, Tip = () => "Every paired phone will need to scan the QR code again" });
        m.Settings.Add(new PanelAction { Order = 100, Glyph = PanelGlyph.Power, Title = "Quit FoldLink", Click = Quit });
        return m;
    }

    void ShowPair()
    {
        if (_pairForm is { IsDisposed: false }) { _pairForm.Activate(); return; }
        _pairForm = new PairForm(_link);
        _pairForm.FormClosed += (_, _) => { _link.CancelPairing(); _pairForm = null; };
        _pairForm.Show();
        _pairForm.Activate();
    }

    void Quit()
    {
        foreach (var f in Features.All) try { f.OnExit(); } catch (Exception e) { Paths.Log("exit hook: " + e.Message); }
        _icon.Visible = false;
        ExitThread();
        Environment.Exit(0);   // Kestrel's host threads
    }
}

/// Shows the pairing QR code; closes itself once the phone has paired.
sealed class PairForm : Form
{
    readonly Label _hint;

    public PairForm(LinkServer link)
    {
        Text = "Pair a Phone with FoldLink";
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(380, 470); BackColor = Color.White; TopMost = true;
        string url = link.NewPairingLink();
        if (Tray.PairLinkFile != null) File.WriteAllText(Tray.PairLinkFile, url);
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);
        var pic = new PictureBox { Image = Image.FromStream(new MemoryStream(png)), SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(30, 20, 320, 320) };
        _hint = new Label
        {
            Text = "On the Fold, open CustomGalaxy Companion and tap \"Pair with PC\", then scan this code.\n\nThe code works once and expires in 5 minutes.",
            Bounds = new Rectangle(20, 350, 340, 80), TextAlign = ContentAlignment.TopCenter, Font = new Font("Segoe UI", 10f),
        };
        var copy = new LinkLabel { Text = "Copy pairing link (emulator / adb)", Bounds = new Rectangle(20, 435, 340, 24), TextAlign = ContentAlignment.TopCenter };
        copy.LinkClicked += (_, _) => Clipboard.SetText(url);
        Controls.AddRange(new Control[] { pic, _hint, copy });
    }

    public void Paired(string name)
    {
        _hint.Text = $"Paired with {name}.";
        _hint.ForeColor = Color.SeaGreen;
        var t = new System.Windows.Forms.Timer { Interval = 1500 };
        t.Tick += (_, _) => { t.Dispose(); Close(); };
        t.Start();
    }
}

/// The tray / menu-bar glyph: a battery filled to the Fold's level, a bolt while charging, hollow and grey when offline.
static class BatteryIcon
{
    public static Icon Draw(int? level, bool charging, bool online)
    {
        int s = SystemInformation.SmallIconSize.Width * 2;   // draw large, Windows scales down cleanly
        using var bmp = new Bitmap(s, s);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float u = s / 32f;
            var fg = online ? Color.White : Color.FromArgb(150, 150, 150);
            using var pen = new Pen(fg, 2.2f * u);
            var body = new RectangleF(2 * u, 9 * u, 25 * u, 14 * u);
            using (var path = Round(body, 3.5f * u)) g.DrawPath(pen, path);
            using (var nub = new SolidBrush(fg)) g.FillRectangle(nub, 28 * u, 13.5f * u, 2.5f * u, 5 * u);
            if (level is int l)
            {
                var fill = new RectangleF(4.6f * u, 11.6f * u, 19.8f * u * Math.Clamp(l, 0, 100) / 100f, 8.8f * u);
                var c = charging ? Color.FromArgb(52, 199, 89) : l <= 20 ? Color.FromArgb(255, 69, 58) : fg;
                using var b = new SolidBrush(c);
                using var fp = Round(fill, 1.5f * u);
                if (fill.Width > 1) g.FillPath(b, fp);
            }
            if (charging)
            {
                var bolt = new[] { new PointF(17 * u, 6 * u), new PointF(10 * u, 17 * u), new PointF(15 * u, 17 * u), new PointF(13 * u, 26 * u), new PointF(21 * u, 14 * u), new PointF(16 * u, 14 * u) };
                using var outline = new Pen(Color.Black, 1.6f * u);
                g.FillPolygon(Brushes.White, bolt);
                g.DrawPolygon(outline, bolt);
            }
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath(); float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
}
