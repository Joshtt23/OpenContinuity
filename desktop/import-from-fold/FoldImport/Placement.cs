// Where FoldImport's windows open: on the monitor where the right-click happened (the cursor position when FoldImport
// started), centred on that monitor's working area and sized for its DPI. Works with monitors at negative coordinates
// and mixed DPI: the process is PerMonitorV2 (FoldImport.csproj ApplicationHighDpiMode), so Cursor.Position and
// Screen bounds are physical pixels, and every form scales from 96-DPI design units (AutoScaleMode.Dpi).
using System.Runtime.InteropServices;

namespace FoldImport;

static class Placement
{
    /// The right-click point (physical pixels). Captured once at start-up, after DPI awareness is set.
    public static Point Anchor { get; set; }
    public static void CaptureAnchor() => Anchor = Cursor.Position;

    // ---- pure geometry (unit-tested headlessly) ----------------------------------------------------------------

    /// The working area of the monitor that contains p; if p is on no monitor, the nearest one.
    public static Rectangle WorkAreaFor(IReadOnlyList<(Rectangle bounds, Rectangle work)> screens, Point p)
    {
        if (screens.Count == 0) return new Rectangle(0, 0, 1024, 768);
        foreach (var s in screens) if (s.bounds.Contains(p)) return s.work;
        return screens.OrderBy(s => Distance2(s.bounds, p)).First().work;
    }

    /// A window of `size` centred on the working area, shrunk to fit if it is bigger.
    public static Rectangle CenterOn(Rectangle work, Size size)
    {
        int w = Math.Min(size.Width, work.Width), h = Math.Min(size.Height, work.Height);
        return new Rectangle(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h);
    }

    /// A window of `size` with its top-left near p (offset by `nudge`), kept entirely inside the working area.
    public static Rectangle NearPoint(Rectangle work, Size size, Point p, int nudge)
    {
        int w = Math.Min(size.Width, work.Width), h = Math.Min(size.Height, work.Height);
        int x = Math.Clamp(p.X - nudge, work.Left, work.Right - w);
        int y = Math.Clamp(p.Y - nudge, work.Top, work.Bottom - h);
        return new Rectangle(x, y, w, h);
    }

    /// 96-DPI design units -> pixels at dpi.
    public static Size Scale(Size logical, int dpi) => new((int)Math.Round(logical.Width * dpi / 96.0), (int)Math.Round(logical.Height * dpi / 96.0));

    static long Distance2(Rectangle r, Point p)
    {
        long dx = p.X < r.Left ? r.Left - p.X : p.X >= r.Right ? p.X - r.Right + 1 : 0;
        long dy = p.Y < r.Top ? r.Top - p.Y : p.Y >= r.Bottom ? p.Y - r.Bottom + 1 : 0;
        return dx * dx + dy * dy;
    }

    // ---- forms ---------------------------------------------------------------------------------------------------

    static IReadOnlyList<(Rectangle bounds, Rectangle work)> Screens() => Screen.AllScreens.Select(s => (s.Bounds, s.WorkingArea)).ToList();
    public static Rectangle AnchorWorkArea() => WorkAreaFor(Screens(), Anchor);

    /// Monitor DPI at a point (physical pixels), 96 if unknown.
    public static int DpiAt(Point p)
    {
        try
        {
            var mon = MonitorFromPoint(new POINT { X = p.X, Y = p.Y }, 2 /*MONITOR_DEFAULTTONEAREST*/);
            return GetDpiForMonitor(mon, 0 /*MDT_EFFECTIVE_DPI*/, out uint x, out _) == 0 ? (int)x : 96;
        }
        catch { return 96; }
    }

    /// Call at the end of a form's constructor (controls laid out in 96-DPI units). The window is created on the
    /// anchor's monitor, so WinForms scales it for that monitor's DPI; once scaled, it is centred (or put next to the
    /// anchor) on that monitor's working area.
    public static void Apply(Form f, bool nearAnchor = false)
    {
        f.AutoScaleDimensions = new SizeF(96f, 96f);
        f.AutoScaleMode = AutoScaleMode.Dpi;
        f.StartPosition = FormStartPosition.Manual;
        var work = AnchorWorkArea();
        f.Location = work.Location;                       // create the window on the right monitor (its DPI)
        f.Load += (_, _) =>
        {
            var wa = AnchorWorkArea();
            f.Bounds = nearAnchor ? NearPoint(wa, f.Size, Anchor, 20) : CenterOn(wa, f.Size);
        };
    }

    /// An invisible owner window in the middle of the anchor monitor: MessageBox.Show(owner, ...) then opens there
    /// instead of on the primary monitor. Dispose it after the message box.
    public static Form MessageOwner()
    {
        var wa = AnchorWorkArea();
        var f = new Form
        {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, Opacity = 0, StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(wa.X + wa.Width / 2 - 1, wa.Y + wa.Height / 2 - 1, 2, 2), TopMost = true,
        };
        f.Show();
        return f;
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);
}
