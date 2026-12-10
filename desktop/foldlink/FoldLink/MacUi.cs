// Mac-like notification panels for FoldLink (toasts and transfer progress), shared by the continuity features.
//   * Always on the monitor where the action happened: the pointer's monitor, or the foreground window's monitor for
//     hotkeys (Monitors.ForPointer / ForWindow). Top-right of that monitor's working area, stacked downwards.
//   * Sized for that monitor's DPI (PerMonitorV2: GetDpiForMonitor; DpiChanged is handled by re-laying out).
//   * Never steals focus (WS_EX_NOACTIVATE, ShowWithoutActivation, MA_NOACTIVATE) and stays on top.
//   * Not NotifyIcon balloons: those land on the primary monitor and WacOS mirrors Windows toasts (duplicates).
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FoldLink;

static class Monitors
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point pt, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

    public static Screen ForPointer() => Screen.FromPoint(Cursor.Position);
    public static Screen ForWindow(IntPtr hwnd) => hwnd != IntPtr.Zero ? Screen.FromHandle(hwnd) : ForPointer();
    public static Screen ForForeground() => ForWindow(GetForegroundWindow());

    /// Effective DPI of a monitor (96 = 100 %).
    public static int Dpi(Screen s)
    {
        var b = s.Bounds;
        IntPtr mon = MonitorFromPoint(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2), 2 /* NEAREST */);
        return GetDpiForMonitor(mon, 0 /* MDT_EFFECTIVE_DPI */, out uint x, out _) == 0 && x > 0 ? (int)x : 96;
    }

    public static bool Dark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int v && v == 0; }
        catch { return false; }
    }
}

/// Icons from Segoe Fluent Icons (Windows 11) / Segoe MDL2 Assets.
static class MacGlyph
{
    public const string Phone = "", Link = "", Copy = "", Download = "", Upload = "",
                        Warning = "", Check = "";
}

/// Base: a borderless, non-activating, top-most rounded panel placed on one monitor. Children paint in logical units
/// (1 unit = 1 px at 100 %) through S.
abstract class MacPanel : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, CS_DROPSHADOW = 0x20000;
    const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
    const int Margin_ = 12, Gap = 10;

    static readonly List<MacPanel> Open = new();
    protected readonly Screen Monitor;
    protected float S = 1f;
    protected readonly bool DarkTheme = Monitors.Dark();
    protected Color Back => DarkTheme ? Color.FromArgb(44, 44, 46) : Color.FromArgb(246, 246, 246);
    protected Color Fore => DarkTheme ? Color.FromArgb(245, 245, 247) : Color.FromArgb(29, 29, 31);
    protected Color Dim => DarkTheme ? Color.FromArgb(174, 174, 178) : Color.FromArgb(110, 110, 115);
    protected static readonly Color Accent = Color.FromArgb(10, 132, 255);

    protected MacPanel(Screen monitor)
    {
        Monitor = monitor;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = Back;
        Text = "FoldLink";
    }

    /// Size at 100 %.
    protected abstract Size LogicalSize { get; }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;   // DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND (Windows 11)
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    /// Show without focus on this panel's monitor.
    public void Popup()
    {
        lock (Open) Open.Add(this);
        Place(Monitors.Dpi(Monitor));
        Show();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        List<MacPanel> rest;
        lock (Open) { Open.Remove(this); rest = Open.Where(p => p.Monitor.DeviceName == Monitor.DeviceName).ToList(); }
        foreach (var p in rest) if (!p.IsDisposed) p.Place(Monitors.Dpi(p.Monitor));   // slide the others up
        base.OnFormClosed(e);
    }

    // PerMonitorV2: we size ourselves for the monitor; don't let WinForms rescale.
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        e.Cancel = true;
        Place(e.DeviceDpiNew);
    }

    void Place(int dpi)
    {
        S = dpi / 96f;
        var wa = Monitor.WorkingArea;
        int y = wa.Top + (int)(Margin_ * S);
        List<MacPanel> before;
        lock (Open) before = Open.TakeWhile(p => p != this).Where(p => p.Monitor.DeviceName == Monitor.DeviceName && !p.IsDisposed).ToList();
        foreach (var p in before) y += p.Height + (int)(Gap * S);
        var ls = LogicalSize;
        var size = new Size((int)Math.Ceiling(ls.Width * S), (int)Math.Ceiling(ls.Height * S));
        Bounds = new Rectangle(wa.Right - size.Width - (int)(Margin_ * S), y, size.Width, size.Height);
        Invalidate();
    }

    // ---- painting helpers (logical units)
    protected RectangleF R(float x, float y, float w, float h) => new(x * S, y * S, w * S, h * S);
    protected Font UiFont(float px, bool bold = false) => new(bold ? "Segoe UI Semibold" : "Segoe UI", px * S, GraphicsUnit.Pixel);

    protected void Text_(Graphics g, string text, float px, Color c, RectangleF r, bool bold = false)
    {
        using var f = UiFont(px, bold);
        TextRenderer.DrawText(g, text, f, Rectangle.Round(r), c,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    static readonly Lazy<string> IconFamily = new(() =>
        FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets");

    protected void Icon_(Graphics g, string glyph, Color circle, RectangleF r)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(circle)) g.FillEllipse(b, r);
        using var f = new Font(IconFamily.Value, r.Height * 0.46f, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, glyph, f, Rectangle.Round(r), Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected void Pill(Graphics g, RectangleF r, string text, bool hot)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var fill = DarkTheme ? Color.FromArgb(hot ? 90 : 72, 72, 74) : Color.FromArgb(hot ? 214 : 228, 228, 230);
        if (!DarkTheme && hot) fill = Color.FromArgb(214, 214, 218);
        using (var b = new SolidBrush(fill)) using (var p = Rounded(r, r.Height / 2)) g.FillPath(b, p);
        using var f = UiFont(12, bold: true);
        TextRenderer.DrawText(g, text, f, Rectangle.Round(r), Fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    protected static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath(); float d = Math.Max(1, rad * 2);
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
}

/// A small notification: icon, title, one line, optional button. Hides after ~4 s (not while the pointer is on it).
sealed class MacToast : MacPanel
{
    readonly string _title, _line, _glyph; readonly Color _tint;
    readonly string? _button; readonly Action? _onButton;
    readonly System.Windows.Forms.Timer _timer = new();
    bool _hot;

    MacToast(Screen monitor, string glyph, Color tint, string title, string line, string? button, Action? onButton, int ms) : base(monitor)
    {
        _glyph = glyph; _tint = tint; _title = title; _line = line; _button = button; _onButton = onButton;
        _timer.Interval = ms;
        _timer.Tick += (_, _) => { if (!Bounds.Contains(Cursor.Position)) Close(); };
        MouseMove += (_, e) => { bool h = ButtonRect().Contains(e.Location); if (h != _hot) { _hot = h; Invalidate(); } };
        MouseLeave += (_, _) => { if (_hot) { _hot = false; Invalidate(); } };
        MouseClick += (_, e) =>
        {
            if (_button != null && ButtonRect().Contains(e.Location)) try { _onButton?.Invoke(); } catch (Exception ex) { Paths.Log("toast action: " + ex.Message); }
            Close();
        };
    }

    protected override Size LogicalSize => new(360, 68);

    RectangleF ButtonRect() => _button == null ? RectangleF.Empty : R(360 - 14 - 104, 20, 104, 28);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Icon_(g, _glyph, _tint, R(14, 16, 36, 36));
        float textW = (_button == null ? 360 - 64 - 14 : 360 - 64 - 14 - 112);
        Text_(g, _title, 13.5f, Fore, R(64, 12, textW, 22), bold: true);
        Text_(g, _line, 12.5f, Dim, R(64, 34, textW, 20));
        if (_button != null) Pill(g, ButtonRect(), _button, _hot);
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); _timer.Start(); }
    protected override void Dispose(bool disposing) { if (disposing) _timer.Dispose(); base.Dispose(disposing); }

    /// Must be called on the UI thread. `monitor` null = the pointer's monitor.
    public static void Notify(Screen? monitor, string glyph, string title, string line, string? button = null, Action? onButton = null,
                            Color? tint = null, int ms = 4000)
        => new MacToast(monitor ?? Monitors.ForPointer(), glyph, tint ?? Accent, title, line, button, onButton, button != null ? ms + 2000 : ms).Popup();

    public static readonly Color Green = Color.FromArgb(52, 199, 89), Orange = Color.FromArgb(255, 159, 10), Red = Color.FromArgb(255, 69, 58);
}

/// "Sending 3 items to Galaxy Z Fold8": current file, a bar, "120 MB of 1.2 GB", Cancel. Thread-safe setters.
sealed class TransferProgressWindow : MacPanel
{
    string _title, _file = "", _detail = "";
    double _fraction;
    bool _hot;
    public event Action? CancelClicked;

    public TransferProgressWindow(Screen monitor, string title) : base(monitor)
    {
        _title = title;
        MouseMove += (_, e) => { bool h = CancelRect().Contains(e.Location); if (h != _hot) { _hot = h; Invalidate(); } };
        MouseLeave += (_, _) => { if (_hot) { _hot = false; Invalidate(); } };
        MouseClick += (_, e) => { if (CancelRect().Contains(e.Location)) CancelClicked?.Invoke(); };
    }

    protected override Size LogicalSize => new(380, 104);
    RectangleF CancelRect() => R(380 - 14 - 76, 14, 76, 26);

    public void SetProgress(string? title, string file, long done, long total)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(() => SetProgress(title, file, done, total)); } catch (InvalidOperationException) { } return; }
        if (title != null) _title = title;
        _file = file;
        _fraction = total > 0 ? Math.Clamp((double)done / total, 0, 1) : 0;
        _detail = $"{FileNames.Size(done)} of {FileNames.Size(total)}";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Icon_(g, MacGlyph.Upload, Accent, R(14, 14, 30, 30));
        Text_(g, _title, 13.5f, Fore, R(54, 14, 380 - 54 - 100, 26), bold: true);
        Pill(g, CancelRect(), "Cancel", _hot);
        Text_(g, _file, 12.5f, Dim, R(14, 48, 352, 18));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = R(14, 72, 352, 6);
        using (var b = new SolidBrush(DarkTheme ? Color.FromArgb(72, 72, 74) : Color.FromArgb(220, 220, 224)))
        using (var p = Rounded(track, track.Height / 2)) g.FillPath(b, p);
        if (_fraction > 0)
        {
            var fill = new RectangleF(track.X, track.Y, Math.Max(track.Height, (float)(track.Width * _fraction)), track.Height);
            using var b = new SolidBrush(Accent);
            using var p = Rounded(fill, track.Height / 2);
            g.FillPath(b, p);
        }
        Text_(g, _detail, 11.5f, Dim, R(14, 82, 352, 18));
    }
}
