// FoldLink control panel: what a left-click on the tray / WacOS menu-bar icon opens (macOS Control Center style).
//   * A borderless popover under the click point, on that click's monitor and sized for its DPI (PerMonitorV2),
//     clamped inside the working area. Rounded by DWM (Windows 11), dark or light after AppsUseLightTheme.
//   * Rounded tiles, top to bottom: header (phone, link, battery) / toggles grid / Now Playing on the Fold / actions /
//     "FoldLink Settings" (expands in place). Everything is owner-drawn by PanelRenderer, which --panel-selftest also
//     uses to render PNGs headlessly (PanelSelfTest.cs).
//   * Features contribute through IFeature.Panel() (a PanelModule of getters, read on the UI thread at each layout);
//     the tray refreshes the open panel after link events and FeatureHost.NotifyPanel().
//   * Dismissed by Escape, deactivation, or a click anywhere outside it (a low-level mouse hook while it is open, so
//     that works even when Windows refuses it the foreground). Keyboard: Tab / Shift+Tab / arrows, Enter or Space,
//     Left/Right on the volume slider.
// Right-click on the icon keeps the classic menu (Program.cs).
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace FoldLink;

// ------------------------------------------------------------------------------------------------ model (features)

/// What one feature adds to the control panel. Getters are called on the UI thread whenever the panel lays out.
sealed class PanelModule
{
    public List<PanelToggle> Toggles { get; } = new();
    public PanelMedia? Media { get; init; }
    public List<PanelAction> Actions { get; } = new();
    /// Items under "FoldLink Settings".
    public List<PanelAction> Settings { get; } = new();
    /// The panel just opened (e.g. ask the phone for fresh state).
    public Action? Opened { get; init; }
}

/// A round-icon tile in the toggles grid. Click == null: status only.
sealed class PanelToggle
{
    public required int Order { get; init; }
    public required string Glyph { get; init; }
    public required string Title { get; init; }
    public Func<string> Status { get; init; } = () => "";
    public Func<bool> On { get; init; } = () => false;
    public Func<bool> Enabled { get; init; } = () => true;
    public Action? Click { get; init; }
    public Func<string?>? Tip { get; init; }
    public Color Tint { get; init; } = PanelTheme.Blue;
}

/// A row in the actions tile or in the settings list. Clicking it closes the panel first, then runs Click.
sealed class PanelAction
{
    public required int Order { get; init; }
    public required string Glyph { get; init; }
    public required string Title { get; init; }
    public required Action Click { get; init; }
    public Func<string?> Hint { get; init; } = () => null;
    public Func<bool> Enabled { get; init; } = () => true;
    public Func<string?>? Tip { get; init; }
}

/// Now Playing. Art belongs to the feature (the panel never disposes it; it is only drawn during paint).
sealed class PanelMedia
{
    public required Func<PanelNowPlaying> State { get; init; }
    public required Action<string> Command { get; init; }     // "prev" | "toggle" | "next"
    public required Action<int> SetVolume { get; init; }
}

sealed record PanelNowPlaying(bool CanControl, bool Active, string Title, string Artist, string App, bool Playing, int Vol,
                              Image? Art, string IdleLine, string? Hint);

sealed record PanelHeader(bool Paired, bool Connected, string Name, string Line, int? Battery, bool Charging);

/// Everything the panel shows: the tray's header plus every feature's module.
sealed class PanelSource
{
    public required Func<PanelHeader> Header { get; init; }
    public required Action Pair { get; init; }
    public required IReadOnlyList<PanelModule> Modules { get; init; }
}

// ------------------------------------------------------------------------------------------------ theme

sealed class PanelTheme
{
    public static readonly Color Blue = Color.FromArgb(10, 132, 255), Indigo = Color.FromArgb(94, 92, 230),
                                 Orange = Color.FromArgb(255, 149, 0), Green = Color.FromArgb(52, 199, 89), Red = Color.FromArgb(255, 69, 58);
    public bool Dark { get; private init; }
    public Color Back, Tile, TileHot, TilePressed, Border, Fore, Dim, OffCircle, OffGlyph, Track, Knob, Divider;

    public static PanelTheme For(bool dark) => dark
        ? new PanelTheme
        {
            Dark = true, Back = Color.FromArgb(30, 30, 32), Tile = Color.FromArgb(52, 52, 55), TileHot = Color.FromArgb(62, 62, 66),
            TilePressed = Color.FromArgb(74, 74, 78), Border = Color.FromArgb(22, 255, 255, 255), Fore = Color.FromArgb(245, 245, 247),
            Dim = Color.FromArgb(160, 160, 166), OffCircle = Color.FromArgb(84, 84, 88), OffGlyph = Color.White,
            Track = Color.FromArgb(84, 84, 88), Knob = Color.FromArgb(242, 242, 244), Divider = Color.FromArgb(30, 255, 255, 255),
        }
        : new PanelTheme
        {
            Dark = false, Back = Color.FromArgb(226, 226, 231), Tile = Color.FromArgb(250, 250, 252), TileHot = Color.FromArgb(240, 240, 244),
            TilePressed = Color.FromArgb(228, 228, 233), Border = Color.FromArgb(18, 0, 0, 0), Fore = Color.FromArgb(29, 29, 31),
            Dim = Color.FromArgb(108, 108, 114), OffCircle = Color.FromArgb(220, 220, 225), OffGlyph = Color.FromArgb(44, 44, 46),
            Track = Color.FromArgb(210, 210, 216), Knob = Color.White, Divider = Color.FromArgb(22, 0, 0, 0),
        };
}

/// Segoe Fluent Icons / MDL2 code points used by the panel and the features' tiles.
static class PanelGlyph
{
    public const string Phone = "", Wifi = "", Video = "", Camera = "", Moon = "", Mouse = "",
                        Ring = "", Send = "", Handoff = "", Settings = "", Prev = "", Next = "",
                        Play = "", Pause = "", Volume = "", Music = "", ChevronDown = "",
                        ChevronUp = "", Add = "", Delete = "", Edit = "", Power = "",
                        Monitor = "";   // TVMonitor (Fold Display)
}

// ------------------------------------------------------------------------------------------------ renderer

enum PanelRegionKind { Toggle, Action, Setting, SettingsHeader, Pair, MediaButton, Slider }

sealed record PanelRegion(string Id, RectangleF Rect, PanelRegionKind Kind, bool Enabled, string? Tip, Action? Invoke, float Radius);

/// Lays out and paints the panel for one theme and scale. Used by the window and by --panel-selftest. UI thread only.
sealed class PanelRenderer : IDisposable
{
    public const float Width = 344, Pad = 12, Gap = 10;
    const float TileRadius = 16;

    readonly PanelSource _src;
    public PanelTheme Theme { get; }
    readonly Dictionary<(float, bool), Font> _fonts = new();
    readonly Dictionary<float, Font> _icons = new();
    float _s = 1f;

    // interaction state (owned by the window)
    public string? Hover, Pressed, Focus;
    public bool ShowFocus, SettingsOpen;
    public int? VolumeOverride;

    // the last layout
    public List<PanelRegion> Regions { get; } = new();
    public float LogicalHeight { get; private set; }
    Snapshot? _snap;

    sealed record ToggleSnap(PanelToggle T, string Status, bool On, bool Enabled, string? Tip);
    sealed record ActionSnap(PanelAction A, string? Hint, bool Enabled, string? Tip);
    sealed record Snapshot(PanelHeader Header, List<ToggleSnap> Toggles, PanelMedia? Media, PanelNowPlaying? Np,
                           List<ActionSnap> Actions, List<ActionSnap> Settings);

    public PanelRenderer(PanelSource src, bool dark) { _src = src; Theme = PanelTheme.For(dark); }

    public float S
    {
        get => _s;
        set { if (Math.Abs(value - _s) > 0.001f) { _s = value; DisposeFonts(); } }
    }

    /// Pixel size at the current scale.
    public Size PixelSize => new((int)Math.Ceiling(Width * _s), (int)Math.Ceiling(LogicalHeight * _s));

    /// Reads every getter once (UI thread) and computes the regions and height.
    public void Layout()
    {
        _snap = Take();
        Pass(null);
    }

    /// Paints from a fresh read of the getters (so nothing a feature has since replaced, e.g. artwork, is drawn).
    public void Paint(Graphics g)
    {
        Layout();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using (var b = new SolidBrush(Theme.Back)) g.FillRectangle(b, 0, 0, Width * _s + 2, LogicalHeight * _s + 2);
        Pass(g);
    }

    public PanelRegion? HitTest(PointF p)
    {
        for (int i = Regions.Count - 1; i >= 0; i--)
        {
            var r = Regions[i];
            var rect = r.Kind == PanelRegionKind.Slider ? RectangleF.Inflate(r.Rect, 4 * _s, 9 * _s) : r.Rect;
            if (rect.Contains(p)) return r;
        }
        return null;
    }

    public PanelRegion? Find(string? id) => id == null ? null : Regions.FirstOrDefault(r => r.Id == id);

    /// Volume 0-100 for a pointer x on the slider; null when there is no slider (nothing playing).
    public int? SliderValue(float x)
    {
        var r = Find("media:vol");
        if (r == null || r.Rect.Width <= 0) return null;
        return (int)Math.Round(Math.Clamp((x - r.Rect.X) / r.Rect.Width, 0, 1) * 100);
    }

    public PanelMedia? Media => _snap?.Media;
    /// Hide Now Playing and the actions (settings open on a monitor too short for everything).
    public bool Compact;
    public int CurrentVolume => VolumeOverride ?? _snap?.Np?.Vol ?? 0;

    Snapshot Take()
    {
        var mods = _src.Modules;
        T Safe<T>(Func<T> f, T fallback) { try { return f(); } catch (Exception e) { Paths.Log("panel: " + e.Message); return fallback; } }
        var toggles = mods.SelectMany(m => m.Toggles).OrderBy(t => t.Order)
            .Select(t => new ToggleSnap(t, Safe(t.Status, ""), Safe(t.On, false), Safe(t.Enabled, false), t.Tip == null ? null : Safe(t.Tip, null)))
            .ToList();
        ActionSnap A(PanelAction a) => new(a, Safe(a.Hint, null), Safe(a.Enabled, false), a.Tip == null ? null : Safe(a.Tip, null));
        var actions = mods.SelectMany(m => m.Actions).OrderBy(a => a.Order).Select(A).ToList();
        var settings = mods.SelectMany(m => m.Settings).OrderBy(a => a.Order).Select(A).ToList();
        var media = mods.Select(m => m.Media).FirstOrDefault(m => m != null);
        var np = media == null ? null : Safe(media.State, null);
        var header = Safe(_src.Header, new PanelHeader(false, false, "FoldLink", "", null, false));
        return new Snapshot(header, toggles, media, np, actions, settings);
    }

    // ---------------------------------------------------------------- one pass: layout (g == null) or paint

    void Pass(Graphics? g)
    {
        var snap = _snap!;
        Regions.Clear();
        float x = Pad, w = Width - 2 * Pad, y = Pad;

        y = Header(g, snap.Header, x, y, w) + Gap;

        // toggles grid, two columns
        if (snap.Toggles.Count > 0)
        {
            float tw = (w - Gap) / 2, th = 58;
            for (int i = 0; i < snap.Toggles.Count; i++)
            {
                float tx = x + (i % 2) * (tw + Gap), ty = y + (i / 2) * (th + Gap);
                Toggle(g, snap.Toggles[i], i, tx, ty, tw, th);
            }
            y += ((snap.Toggles.Count + 1) / 2) * (th + Gap);
        }

        bool compact = Compact && SettingsOpen;
        if (!compact && snap.Media != null && snap.Np != null) y = Media_(g, snap.Media, snap.Np, x, y, w) + Gap;

        if (!compact && snap.Actions.Count > 0)
        {
            float rh = 42, h = 6 + rh * snap.Actions.Count + 6;
            TileBg(g, x, y, w, h, false, false);
            for (int i = 0; i < snap.Actions.Count; i++)
                Row(g, snap.Actions[i], $"act:{i}", PanelRegionKind.Action, x + 6, y + 6 + i * rh, w - 12, rh, 28);
            y += h + Gap;
        }

        // footer: "FoldLink Settings" (expands in place)
        {
            float rh = 34;
            var r = Rr(x, y, w, rh);
            string id = "settings";
            Add(id, r, PanelRegionKind.SettingsHeader, true, SettingsOpen ? "Hide FoldLink settings" : "Pair, forget, deck shortcuts, quit", null, 10);
            if (g != null)
            {
                Highlight(g, id, r, 10, alwaysTile: false);
                Glyph(g, PanelGlyph.Settings, 14, Theme.Dim, Rr(x + 8, y, 22, rh));
                Text(g, "FoldLink Settings…", 13, Theme.Fore, Rr(x + 36, y, w - 70, rh));
                Glyph(g, SettingsOpen ? PanelGlyph.ChevronUp : PanelGlyph.ChevronDown, 11, Theme.Dim, Rr(x + w - 30, y, 22, rh));
                FocusRing(g, id, r, 10);
            }
            y += rh;
            if (SettingsOpen && snap.Settings.Count > 0)
            {
                y += 4;
                float sh = 36, h = 6 + sh * snap.Settings.Count + 6;
                TileBg(g, x, y, w, h, false, false);
                for (int i = 0; i < snap.Settings.Count; i++)
                    Row(g, snap.Settings[i], $"set:{i}", PanelRegionKind.Setting, x + 6, y + 6 + i * sh, w - 12, sh, 24);
                y += h;
            }
        }
        LogicalHeight = y + Pad;
    }

    float Header(Graphics? g, PanelHeader h, float x, float y, float w)
    {
        float th = 68;
        TileBg(g, x, y, w, th, false, false);
        if (g != null)
        {
            Circle(g, Rr(x + 12, y + 14, 40, 40), h.Connected ? Theme.Dark ? PanelTheme.Blue : PanelTheme.Blue : Theme.OffCircle,
                   PanelGlyph.Phone, h.Connected ? Color.White : Theme.OffGlyph, 18);
        }
        float textW = w - 64 - (h.Paired ? (h.Battery != null ? 92 : 12) : 112);
        if (g != null)
        {
            Text(g, h.Name, 15, Theme.Fore, Rr(x + 62, y + 13, textW, 22), bold: true);
            if (h.Connected) Glyph(g, PanelGlyph.Wifi, 11, Theme.Dim, Rr(x + 62, y + 36, 14, 18));
            Text(g, h.Line, 12, Theme.Dim, Rr(x + 62 + (h.Connected ? 17 : 0), y + 36, textW - (h.Connected ? 17 : 0), 18));
        }
        if (!h.Paired)
        {
            var b = Rr(x + w - 12 - 100, y + 20, 100, 28);
            Add("pair", b, PanelRegionKind.Pair, true, "Show the QR code to pair the Fold", _src.Pair, 14);
            if (g != null)
            {
                var fill = Pressed == "pair" ? Shade(PanelTheme.Blue, -20) : Hover == "pair" ? Shade(PanelTheme.Blue, 14) : PanelTheme.Blue;
                Fill(g, b, b.Height / 2, fill);
                Text(g, "Pair a Phone…", 12, Color.White, b, bold: true, center: true);
                FocusRing(g, "pair", b, b.Height / 2);
            }
        }
        else if (h.Battery is int level && g != null)
        {
            var body = Rr(x + w - 12 - 36, y + 26, 33, 16);
            Battery(g, body, level, h.Charging);
            Text(g, $"{level}%", 14, Theme.Fore, Rr(x + w - 12 - 36 - 50, y + 24, 46, 20), bold: true, right: true);
        }
        return y + th;
    }

    void Toggle(Graphics? g, ToggleSnap t, int i, float x, float y, float w, float h)
    {
        string id = $"tog:{i}";
        var r = Rr(x, y, w, h);
        bool clickable = t.Enabled && t.T.Click != null;
        Add(id, r, PanelRegionKind.Toggle, clickable, t.Tip ?? t.T.Title, t.T.Click, TileRadius);
        if (g == null) return;
        TileBg(g, x, y, w, h, clickable && Hover == id, clickable && Pressed == id);
        var circle = t.On ? t.T.Tint : Theme.OffCircle;
        if (!t.Enabled) circle = Color.FromArgb(120, circle);
        Circle(g, Rr(x + 10, y + 13, 32, 32), circle, t.T.Glyph, t.On ? Color.White : Fade(Theme.OffGlyph, t.Enabled), 14);
        Text(g, t.T.Title, 13, Fade(Theme.Fore, t.Enabled), Rr(x + 50, y + 10, w - 56, 20), bold: true);
        Text(g, t.Status, 11.5f, Fade(Theme.Dim, t.Enabled), Rr(x + 50, y + 29, w - 56, 18));
        FocusRing(g, id, r, TileRadius);
    }

    float Media_(Graphics? g, PanelMedia media, PanelNowPlaying np, float x, float y, float w)
    {
        if (!np.Active)
        {
            float ih = np.Hint != null ? 64 : 56;
            TileBg(g, x, y, w, ih, false, false);
            if (g != null)
            {
                Circle(g, Rr(x + 12, y + 12, 32, 32), Theme.OffCircle, PanelGlyph.Music, Theme.OffGlyph, 14);
                Text(g, "Now Playing", 13, Theme.Fore, Rr(x + 54, y + (np.Hint != null ? 9 : 10), w - 64, 18), bold: true);
                Text(g, np.IdleLine, 11.5f, Theme.Dim, Rr(x + 54, y + (np.Hint != null ? 27 : 28), w - 64, 17));
                if (np.Hint != null) Text(g, np.Hint, 11, PanelTheme.Orange, Rr(x + 54, y + 43, w - 64, 16));
            }
            return y + ih;
        }

        float h = 124;
        TileBg(g, x, y, w, h, false, false);
        var art = Rr(x + 12, y + 12, 56, 56);
        if (g != null)
        {
            if (np.Art != null) ArtImage(g, np.Art, art, 9 * _s);
            else
            {
                Fill(g, art, 9 * _s, Theme.OffCircle);
                Glyph(g, PanelGlyph.Music, 22, Theme.OffGlyph, art);
            }
            float tx = x + 80, tw = w - 92;
            Text(g, np.Title.Length > 0 ? np.Title : "Playing", 13.5f, Theme.Fore, Rr(tx, y + 13, tw, 19), bold: true);
            Text(g, np.Artist, 12, Theme.Dim, Rr(tx, y + 32, tw, 18));
            if (np.App.Length > 0) Text(g, np.App.ToUpperInvariant() + " · ON FOLD", 10, Theme.Dim, Rr(tx, y + 51, tw, 15));
        }

        // transport (left) and volume (right) on one row
        float cy = y + 80;
        var buttons = new[] { ("media:prev", PanelGlyph.Prev, "prev", "Previous", 15f),
                              ("media:toggle", np.Playing ? PanelGlyph.Pause : PanelGlyph.Play, "toggle", np.Playing ? "Pause" : "Play", 18f),
                              ("media:next", PanelGlyph.Next, "next", "Next", 15f) };
        for (int i = 0; i < buttons.Length; i++)
        {
            var (id, glyph, cmd, tip, size) = buttons[i];
            var b = Rr(x + 8 + i * 36, cy, 34, 34);
            Add(id, b, PanelRegionKind.MediaButton, np.CanControl, tip, () => media.Command(cmd), 17 * _s);
            if (g != null)
            {
                if (np.CanControl && (Hover == id || Pressed == id))
                    Fill(g, b, b.Height / 2, Pressed == id ? Theme.TilePressed : Theme.TileHot);
                Glyph(g, glyph, size, Fade(Theme.Fore, np.CanControl), b);
                FocusRing(g, id, b, b.Height / 2);
            }
        }
        float sx = x + 128;
        if (g != null) Glyph(g, PanelGlyph.Volume, 13, Theme.Dim, Rr(sx, cy, 18, 34));
        var track = Rr(sx + 26, cy + 14, x + w - 16 - (sx + 26), 6);
        int vol = Math.Clamp(VolumeOverride ?? np.Vol, 0, 100);
        Add("media:vol", track, PanelRegionKind.Slider, np.CanControl, $"Fold volume {vol}%", null, 3 * _s);
        if (g != null)
        {
            Fill(g, track, track.Height / 2, Theme.Track);
            var fill = new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * vol / 100f), track.Height);
            Fill(g, fill, track.Height / 2, Fade(Theme.Dark ? Color.White : Color.FromArgb(60, 60, 64), np.CanControl));
            float kd = 16 * _s, kx = track.X + track.Width * vol / 100f - kd / 2;
            var knob = new RectangleF(Math.Clamp(kx, track.X - kd / 2, track.Right - kd / 2), track.Y + track.Height / 2 - kd / 2, kd, kd);
            using (var sh = new SolidBrush(Color.FromArgb(50, 0, 0, 0))) g.FillEllipse(sh, knob.X, knob.Y + 1 * _s, knob.Width, knob.Height);
            using (var kb = new SolidBrush(Theme.Knob)) g.FillEllipse(kb, knob);
            if (Hover == "media:vol" || Pressed == "media:vol")
                using (var p = new Pen(Theme.Border, 1 * _s)) g.DrawEllipse(p, knob);
            FocusRing(g, "media:vol", RectangleF.Inflate(track, 6 * _s, 8 * _s), 10 * _s);
        }
        return y + h;
    }

    void Row(Graphics? g, ActionSnap a, string id, PanelRegionKind kind, float x, float y, float w, float h, float icon)
    {
        var r = Rr(x, y, w, h);
        Add(id, r, kind, a.Enabled, a.Tip ?? a.A.Title, a.A.Click, 10 * _s);
        if (g == null) return;
        if (a.Enabled && (Hover == id || Pressed == id)) Fill(g, r, 10 * _s, Pressed == id ? Theme.TilePressed : Theme.TileHot);
        float iy = y + (h - icon) / 2;
        Circle(g, Rr(x + 6, iy, icon, icon), Fade(Theme.OffCircle, a.Enabled), a.A.Glyph, Fade(Theme.OffGlyph, a.Enabled), icon * 0.45f);
        float hintW = a.Hint == null ? 0 : Math.Min(120, 8 + MeasureLogical(g, a.Hint, 11.5f));
        Text(g, a.A.Title, 13, Fade(Theme.Fore, a.Enabled), Rr(x + icon + 16, y, w - icon - 24 - hintW, h));
        if (a.Hint != null) Text(g, a.Hint, 11.5f, Theme.Dim, Rr(x + w - 10 - hintW, y, hintW, h), right: true);
        FocusRing(g, id, r, 10 * _s);
    }

    // ---------------------------------------------------------------- drawing helpers

    RectangleF Rr(float x, float y, float w, float h) => new(x * _s, y * _s, w * _s, h * _s);

    void Add(string id, RectangleF r, PanelRegionKind kind, bool enabled, string? tip, Action? invoke, float radiusPx) =>
        Regions.Add(new PanelRegion(id, r, kind, enabled, tip, invoke, radiusPx));

    void TileBg(Graphics? g, float x, float y, float w, float h, bool hot, bool pressed)
    {
        if (g == null) return;
        var r = Rr(x, y, w, h);
        Fill(g, r, TileRadius * _s, pressed ? Theme.TilePressed : hot ? Theme.TileHot : Theme.Tile);
        using var p = new Pen(Theme.Border, 1 * _s);
        using var path = Rounded(RectangleF.Inflate(r, -0.5f * _s, -0.5f * _s), TileRadius * _s);
        g.DrawPath(p, path);
    }

    void Highlight(Graphics g, string id, RectangleF r, float radius, bool alwaysTile)
    {
        if (alwaysTile || Hover == id || Pressed == id)
            Fill(g, r, radius * _s, Pressed == id ? Theme.TilePressed : Theme.TileHot);
    }

    void FocusRing(Graphics g, string id, RectangleF r, float radiusPx)
    {
        if (!ShowFocus || Focus != id) return;
        using var p = new Pen(Color.FromArgb(200, PanelTheme.Blue), 2 * _s);
        using var path = Rounded(RectangleF.Inflate(r, -1 * _s, -1 * _s), Math.Max(2, radiusPx - 1 * _s));
        g.DrawPath(p, path);
    }

    static void Fill(Graphics g, RectangleF r, float radius, Color c)
    {
        using var b = new SolidBrush(c);
        using var p = Rounded(r, radius);
        g.FillPath(b, p);
    }

    void Circle(Graphics g, RectangleF r, Color fill, string glyph, Color glyphColor, float glyphPx)
    {
        using (var b = new SolidBrush(fill)) g.FillEllipse(b, r);
        Glyph(g, glyph, glyphPx, glyphColor, r);
    }

    // Text is drawn by GDI+ with grayscale anti-aliasing (as macOS does): identical in the window and in the
    // --panel-selftest bitmaps, and free of ClearType fringes on the tinted tiles.
    static StringFormat Format(StringAlignment h)
    {
        var f = (StringFormat)StringFormat.GenericTypographic.Clone();
        f.Alignment = h; f.LineAlignment = StringAlignment.Center; f.Trimming = StringTrimming.EllipsisCharacter;
        f.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
        f.HotkeyPrefix = HotkeyPrefix.None;
        return f;
    }
    static readonly StringFormat Near = Format(StringAlignment.Near), Center = Format(StringAlignment.Center), Far = Format(StringAlignment.Far);

    void Glyph(Graphics g, string glyph, float px, Color c, RectangleF r)
    {
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var b = new SolidBrush(c);
        g.DrawString(glyph, IconFont(px), b, r, Center);
    }

    void Text(Graphics g, string text, float px, Color c, RectangleF r, bool bold = false, bool center = false, bool right = false)
    {
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var b = new SolidBrush(c);
        g.DrawString(text, UiFont(px, bold), b, r, center ? Center : right ? Far : Near);
    }

    float MeasureLogical(Graphics g, string text, float px) => g.MeasureString(text, UiFont(px, false), PointF.Empty, Near).Width / _s;

    void ArtImage(Graphics g, Image img, RectangleF r, float radius)
    {
        using var tb = new TextureBrush(img, WrapMode.Clamp);
        tb.TranslateTransform(r.X, r.Y);
        tb.ScaleTransform(r.Width / img.Width, r.Height / img.Height);
        using var p = Rounded(r, radius);
        g.FillPath(tb, p);
    }

    void Battery(Graphics g, RectangleF body, int level, bool charging)
    {
        float u = _s;
        var outline = Color.FromArgb(Theme.Dark ? 150 : 130, Theme.Fore);
        using (var pen = new Pen(outline, 1.2f * u))
        using (var path = Rounded(body, 4.5f * u)) g.DrawPath(pen, path);
        using (var nub = new SolidBrush(outline))
        using (var np = Rounded(new RectangleF(body.Right + 1.5f * u, body.Y + body.Height * 0.32f, 2.2f * u, body.Height * 0.36f), 1 * u))
            g.FillPath(nub, np);
        var inner = RectangleF.Inflate(body, -2.4f * u, -2.4f * u);
        var c = charging ? PanelTheme.Green : level <= 20 ? PanelTheme.Red : Theme.Fore;
        var fill = new RectangleF(inner.X, inner.Y, Math.Max(2 * u, inner.Width * Math.Clamp(level, 0, 100) / 100f), inner.Height);
        Fill(g, fill, 2.4f * u, c);
        if (charging)
        {
            float cx = body.X + body.Width / 2, cy = body.Y + body.Height / 2, k = body.Height / 16f;
            var bolt = new[]
            {
                new PointF(cx + 1.5f * k, cy - 8.5f * k), new PointF(cx - 4.5f * k, cy + 1f * k), new PointF(cx - 0.3f * k, cy + 1f * k),
                new PointF(cx - 1.5f * k, cy + 8.5f * k), new PointF(cx + 4.5f * k, cy - 1f * k), new PointF(cx + 0.3f * k, cy - 1f * k),
            };
            using var stroke = new Pen(Theme.Tile, 1.6f * u) { LineJoin = LineJoin.Round };
            g.DrawPolygon(stroke, bolt);
            using var white = new SolidBrush(Theme.Dark ? Color.White : Color.FromArgb(29, 29, 31));
            g.FillPolygon(white, bolt);
        }
    }

    static Color Fade(Color c, bool enabled) => enabled ? c : Color.FromArgb(Math.Max(40, c.A * 45 / 100), c);
    static Color Shade(Color c, int d) => Color.FromArgb(c.A, Math.Clamp(c.R + d, 0, 255), Math.Clamp(c.G + d, 0, 255), Math.Clamp(c.B + d, 0, 255));

    public static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = Math.Max(1, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    // ---------------------------------------------------------------- fonts (cached per scale, disposed with the renderer)

    static readonly Lazy<(string regular, string bold, string icons)> Families = new(() =>
    {
        using var installed = new InstalledFontCollection();
        var names = installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool variable = names.Contains("Segoe UI Variable Text") && names.Contains("Segoe UI Variable Text Semibold");
        return (variable ? "Segoe UI Variable Text" : "Segoe UI",
                variable ? "Segoe UI Variable Text Semibold" : "Segoe UI Semibold",
                names.Contains("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets");
    });

    Font UiFont(float px, bool bold)
    {
        if (!_fonts.TryGetValue((px, bold), out var f))
            _fonts[(px, bold)] = f = new Font(bold ? Families.Value.bold : Families.Value.regular, px * _s, GraphicsUnit.Pixel);
        return f;
    }

    Font IconFont(float px)
    {
        if (!_icons.TryGetValue(px, out var f)) _icons[px] = f = new Font(Families.Value.icons, px * _s, GraphicsUnit.Pixel);
        return f;
    }

    void DisposeFonts()
    {
        foreach (var f in _fonts.Values) f.Dispose();
        foreach (var f in _icons.Values) f.Dispose();
        _fonts.Clear(); _icons.Clear();
    }

    public void Dispose() => DisposeFonts();
}

// ------------------------------------------------------------------------------------------------ the window

sealed class ControlPanel : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point pt);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public Point pt; public uint mouseData, flags, time; public IntPtr extra; }

    const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, CS_DROPSHADOW = 0x20000;
    const int WH_MOUSE_LL = 14;

    /// When a click outside last closed a panel (the tray uses it so that clicking the icon again only closes it).
    public static long LastOutsideCloseAt = long.MinValue / 2;

    readonly PanelRenderer _r;
    readonly PanelSource _src;
    readonly Screen _monitor;
    readonly Point _anchor;
    readonly ToolTip _tip = new() { InitialDelay = 500, ReshowDelay = 100, AutoPopDelay = 10_000, ShowAlways = true };
    readonly System.Windows.Forms.Timer _coalesce = new() { Interval = 40 };
    readonly System.Windows.Forms.Timer _volExpire = new() { Interval = 1600 };   // drop the slider override after this
    LowLevelMouseProc? _hookProc;
    IntPtr _hook;
    string? _tipShown;
    bool _dragging, _closing;
    DateTime _volTouched;

    public ControlPanel(PanelSource src, Point anchor, bool dark)
    {
        _src = src;
        _anchor = anchor;
        _monitor = Screen.FromPoint(anchor);
        _r = new PanelRenderer(src, dark);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;
        BackColor = _r.Theme.Back;
        Text = "FoldLink";
        AccessibleName = "FoldLink control panel";
        AccessibleRole = AccessibleRole.Dialog;
        _coalesce.Tick += (_, _) => { _coalesce.Stop(); Relayout(); };
        _volExpire.Tick += (_, _) => { _volExpire.Stop(); RefreshState(); };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;   // DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND (Windows 11; ignored before)
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        int dark = _r.Theme.Dark ? 1 : 0;   // DWMWA_USE_IMMERSIVE_DARK_MODE: the border DWM draws follows the theme
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    /// Show under the anchor, take the keyboard, start watching for outside clicks. UI thread.
    public void Open()
    {
        foreach (var m in _src.Modules)
            try { m.Opened?.Invoke(); } catch (Exception e) { Paths.Log("panel: opened hook: " + e.Message); }
        Place(Monitors.Dpi(_monitor));
        Show();
        Activate();
        SetForegroundWindow(Handle);
        _hookProc = OnMouseHook;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) Paths.Log("panel: mouse hook unavailable; closes on deactivate/Escape only");
    }

    /// State changed somewhere: re-read and repaint soon (coalesced). UI thread.
    public void RefreshState()
    {
        if (IsDisposed || _closing) return;
        if (!_coalesce.Enabled) _coalesce.Start();
    }

    void Relayout()
    {
        if (IsDisposed || _closing) return;
        if (_r.VolumeOverride != null && !_dragging && (DateTime.UtcNow - _volTouched).TotalSeconds > 1.5) _r.VolumeOverride = null;
        Place(DeviceDpiSafe());   // lays out; setting unchanged bounds is a no-op
        if (_dragging && _r.Find("media:vol") is not { Enabled: true }) EndDrag();   // the slider went away mid-drag
        if (_r.Focus != null && _r.Find(_r.Focus) == null) _r.Focus = null;
    }

    int DeviceDpiSafe() => (int)Math.Round(_r.S * 96);

    void Place(int dpi)
    {
        _r.S = dpi / 96f;
        _r.Compact = false;
        _r.Layout();
        if (_r.SettingsOpen && _r.PixelSize.Height > _monitor.WorkingArea.Height - 16 * _r.S) { _r.Compact = true; _r.Layout(); }
        Bounds = Placement(_monitor.Bounds, _monitor.WorkingArea, _anchor, _r.PixelSize, _r.S);
        Invalidate();
    }

    /// Where the panel goes for a click at `anchor` on a monitor (pure: --panel-selftest checks it on the owner's layout).
    public static Rectangle Placement(Rectangle monitor, Rectangle workArea, Point anchor, Size size, float scale)
    {
        var wa = workArea;
        int gap = (int)(8 * scale);
        int x = anchor.X - size.Width / 2;
        // the icon sits in a menu bar at the top of the monitor (WacOS): open below it; a click low on the monitor
        // (a bottom taskbar) opens above it instead
        int y = anchor.Y < monitor.Top + monitor.Height / 2 ? Math.Max(wa.Top + gap, anchor.Y + (int)(16 * scale)) : anchor.Y - gap - size.Height;
        x = Math.Clamp(x, wa.Left + gap, Math.Max(wa.Left + gap, wa.Right - gap - size.Width));
        y = Math.Clamp(y, wa.Top + gap, Math.Max(wa.Top + gap, wa.Bottom - gap - size.Height));
        return new Rectangle(x, y, size.Width, Math.Min(size.Height, wa.Height - 2 * gap));
    }

    // PerMonitorV2: we size ourselves for the click's monitor; don't let WinForms rescale.
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        e.Cancel = true;
        Place(e.DeviceDpiNew);
    }

    protected override void OnPaint(PaintEventArgs e) => _r.Paint(e.Graphics);
    protected override void OnPaintBackground(PaintEventArgs e) { }

    // ---------------------------------------------------------------- mouse

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging) { if (_r.SliderValue(e.X) is int v) SetVolume(v); return; }
        var hit = _r.HitTest(e.Location);
        string? id = hit is { Enabled: true } ? hit.Id : null;
        if (id != _r.Hover) { _r.Hover = id; Invalidate(); }
        string? tip = hit?.Tip;
        if (tip != _tipShown) { _tipShown = tip; _tip.SetToolTip(this, tip ?? ""); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_r.Hover != null && !_dragging) { _r.Hover = null; Invalidate(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var hit = _r.HitTest(e.Location);
        if (hit is not { Enabled: true }) return;
        _r.ShowFocus = false;
        _r.Pressed = hit.Id;
        if (hit.Kind == PanelRegionKind.Slider && _r.SliderValue(e.X) is int v) { _dragging = true; Capture = true; SetVolume(v); }
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        string? pressed = _r.Pressed;
        _r.Pressed = null;
        if (_dragging) { EndDrag(); return; }
        var hit = _r.HitTest(e.Location);
        Invalidate();
        if (hit != null && hit.Id == pressed) Activate_(hit);
    }

    void EndDrag()
    {
        _dragging = false;
        _r.Pressed = null;
        if (Capture) Capture = false;
        Invalidate();
    }

    // capture taken away mid-drag (another window, Windows cancelling it): stop following the pointer
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (_dragging && !Capture) EndDrag();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var vol = _r.Find("media:vol");
        if (vol is not { Enabled: true }) return;
        // over the Now Playing controls row only
        var row = new RectangleF(0, vol.Rect.Y - 24 * _r.S, Width, vol.Rect.Height + 48 * _r.S);
        if (row.Contains(e.Location)) SetVolume(_r.CurrentVolume + Math.Sign(e.Delta) * 5);
    }

    void SetVolume(int v)
    {
        v = Math.Clamp(v, 0, 100);
        _volTouched = DateTime.UtcNow;
        if (_r.VolumeOverride == v) return;
        _r.VolumeOverride = v;
        try { _r.Media?.SetVolume(v); } catch (Exception e) { Paths.Log("panel: volume: " + e.Message); }
        Invalidate();
        // drop the override once the phone has had time to report the level back
        _volExpire.Stop(); _volExpire.Start();
    }

    // ---------------------------------------------------------------- activation of a region

    void Activate_(PanelRegion hit)
    {
        if (!hit.Enabled) return;
        switch (hit.Kind)
        {
            case PanelRegionKind.SettingsHeader:
                _r.SettingsOpen = !_r.SettingsOpen;
                Relayout();
                return;
            case PanelRegionKind.Slider:
                return;
            case PanelRegionKind.Toggle or PanelRegionKind.MediaButton:
                Run(hit.Invoke);
                RefreshState();
                return;
            default:   // actions, settings, Pair: these open windows or dialogs, so the panel goes first
                var action = hit.Invoke;
                var ctx = SynchronizationContext.Current;
                Close();
                if (action != null)
                {
                    if (ctx != null) ctx.Post(_ => Run(action), null); else Run(action);
                }
                return;
        }
    }

    static void Run(Action? a)
    {
        try { a?.Invoke(); } catch (Exception e) { Paths.Log("panel: action failed: " + e.Message); }
    }

    // ---------------------------------------------------------------- keyboard

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var focusables = _r.Regions.Where(r => r.Enabled).ToList();
        int idx = focusables.FindIndex(r => r.Id == _r.Focus);
        void Move(int d)
        {
            if (focusables.Count == 0) return;
            idx = idx < 0 ? (d > 0 ? 0 : focusables.Count - 1) : (idx + d + focusables.Count) % focusables.Count;
            _r.Focus = focusables[idx].Id;
            _r.ShowFocus = true;
            string? tip = focusables[idx].Tip;
            Invalidate();
            AccessibleDescription = tip;
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
        }
        var current = idx >= 0 ? focusables[idx] : null;
        switch (keyData)
        {
            case Keys.Escape: Close(); return true;
            case Keys.Tab: case Keys.Down: Move(1); return true;
            case Keys.Shift | Keys.Tab: case Keys.Up: Move(-1); return true;
            case Keys.Left or Keys.Right when current?.Kind == PanelRegionKind.Slider:
                SetVolume(_r.CurrentVolume + (keyData == Keys.Right ? 5 : -5)); return true;
            case Keys.Left: Move(-1); return true;
            case Keys.Right: Move(1); return true;
            case Keys.Enter: case Keys.Space:
                if (current != null) Activate_(current);
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ---------------------------------------------------------------- dismissal

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!_closing && !IsDisposed) BeginInvoke(() => { if (!IsDisposed && !_closing && !ContainsFocus) Close(); });
    }

    IntPtr OnMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // runs on this (UI) thread between messages: keep it short, close later
        if (nCode >= 0 && wParam.ToInt32() is 0x201 or 0x204 or 0x207 or 0x20B && !_closing)   // L/R/M/X button down
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            // our own windows (the panel's tooltip, FoldLink toasts) don't count as outside
            if (!Bounds.Contains(info.pt) && !OwnWindowAt(info.pt))
            {
                LastOutsideCloseAt = Environment.TickCount64;
                BeginInvoke(() => { if (!IsDisposed && !_closing) Close(); });
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    static bool OwnWindowAt(Point pt)
    {
        IntPtr w = WindowFromPoint(pt);
        if (w == IntPtr.Zero) return false;
        GetWindowThreadProcessId(w, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _closing = true;
        Unhook();
        base.OnFormClosing(e);
    }

    void Unhook()
    {
        if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
    }

    protected override void Dispose(bool disposing)
    {
        Unhook();
        if (disposing)
        {
            _coalesce.Dispose();
            _volExpire.Dispose();
            _tip.Dispose();
            _r.Dispose();
        }
        base.Dispose(disposing);
    }
}
