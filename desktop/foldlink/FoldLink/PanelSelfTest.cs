// FoldLink.exe --panel-selftest: builds the control panel (ControlPanel.cs) from fake state and renders it headlessly
// to PNG files in %TEMP% (light and dark; connected and playing, connected and idle, disconnected, not paired,
// settings open; one at 150 %), each on a wallpaper-like backdrop with a soft shadow, so the look can be checked
// without the live app. Also checks the layout: regions, hit-testing, the volume slider and the module order.
// No mutex, no server port, no window, no registry writes. Exit code 0 = all checks passed.
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FoldLink;

static class PanelSelfTest
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    sealed class Fake
    {
        public bool Paired = true, Connected = true, Playing = true, Active = true, Ringing, Webcam = true, Deck = true, Charging = true;
        public int Battery = 82, Vol = 64;
        public string? LastCommand; public int? LastVolume; public int Pairs;
    }

    public static int Run()
    {
        if (!Console.IsOutputRedirected) AttachConsole(-1);
        int fails = 0;
        void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}"); if (!ok) fails++; }
        using var art = MakeArt();
        string dir = Path.GetTempPath();
        try
        {
            var cases = new (string name, Action<Fake> setup, bool settings, float scale)[]
            {
                ("playing", _ => { }, false, 1f),
                ("idle", f => { f.Active = false; f.Playing = false; f.Charging = false; f.Battery = 17; f.Ringing = true; }, false, 1f),
                ("disconnected", f => { f.Connected = false; }, false, 1f),
                ("unpaired", f => { f.Connected = false; f.Paired = false; }, false, 1f),
                ("settings", f => { f.Playing = false; f.Webcam = false; }, true, 1f),
                ("playing-150", _ => { }, false, 1.5f),
            };
            foreach (bool dark in new[] { true, false })
                foreach (var (name, setup, settings, scale) in cases)
                {
                    var fake = new Fake();
                    setup(fake);
                    using var r = new PanelRenderer(Source(fake, art), dark) { S = scale, SettingsOpen = settings };
                    r.Layout();
                    string path = Path.Combine(dir, $"FoldLinkPanel-{(dark ? "dark" : "light")}-{name}.png");
                    Save(r, dark, path);
                    Console.WriteLine($"wrote {path} ({r.PixelSize.Width}x{r.PixelSize.Height})");
                }

            // ---- layout checks (dark, connected, playing, 100 %)
            var f0 = new Fake();
            using var p = new PanelRenderer(Source(f0, art), dark: true);
            p.Layout();
            string[] ids = { "tog:0", "tog:1", "tog:2", "tog:3", "tog:4", "media:prev", "media:toggle", "media:next", "media:vol", "act:0", "act:1", "act:2", "settings" };
            Check(ids.All(id => p.Find(id) != null), "every tile, media control, action and the settings row has a region");
            Check(p.Find("pair") == null, "no Pair button while paired");
            Check(p.Regions.All(r => r.Rect.Right <= PanelRenderer.Width + 0.5f && r.Rect.Bottom <= p.LogicalHeight + 0.5f), "regions inside the panel");
            var tog0 = p.Find("tog:0")!;
            Check(p.HitTest(new PointF(tog0.Rect.X + 20, tog0.Rect.Y + 20))?.Id == "tog:0", "hit-test finds the first toggle");
            Check(tog0.Tip?.Contains("Webcam") == true, "first toggle is the webcam (module order)");
            var vol = p.Find("media:vol")!;
            Check(p.SliderValue(vol.Rect.X) == 0 && p.SliderValue(vol.Rect.Right) == 100 && p.SliderValue(vol.Rect.X + vol.Rect.Width / 2) == 50, "slider maps 0..100");
            p.Find("media:toggle")!.Invoke!();
            Check(f0.LastCommand == "toggle", "play/pause sends toggle");
            float h = p.LogicalHeight;
            p.SettingsOpen = true; p.Layout();
            Check(p.LogicalHeight > h && p.Find("set:0") != null && p.Find("set:3") != null, "settings expand in place (4 items)");
            var f1 = new Fake { Connected = false, Paired = false };
            using var q = new PanelRenderer(Source(f1, art), dark: false);
            q.Layout();
            Check(q.Find("pair") is { Enabled: true }, "Pair button when no phone is paired");
            q.Find("pair")!.Invoke!();
            Check(f1.Pairs == 1, "Pair button opens pairing");
            Check(q.Find("media:vol") == null && q.Find("tog:4") is { Enabled: false } && q.Find("tog:1") is { Enabled: false }, "disconnected: no media controls, Play Sound and Fold Display disabled");
            using var big = new PanelRenderer(Source(new Fake(), art), dark: true) { S = 1.5f };
            big.Layout();
            Check(Math.Abs(big.PixelSize.Width - p.PixelSize.Width * 1.5f) <= 2, "150 % is 1.5x wide");

            // ---- placement on the owner's monitors (WacOS menu bar at the top of each; working areas assumed = bounds
            // minus a 30 px bar at the top for the test)
            var monitors = new[] { new Rectangle(0, 0, 3440, 1440), new Rectangle(714, -1080, 1920, 1080),
                                   new Rectangle(-1440, -1111, 1440, 2560), new Rectangle(3440, -1109, 1440, 2560) };
            foreach (var mon in monitors)
                foreach (float sc in new[] { 1f, 1.5f })
                    foreach (int ax in new[] { mon.Left + 5, mon.Left + mon.Width / 2, mon.Right - 5 })
                    {
                        var wa = new Rectangle(mon.X, mon.Y + 30, mon.Width, mon.Height - 30);
                        var size = new Size((int)(PanelRenderer.Width * sc), (int)(560 * sc));
                        var anchor = new Point(ax, mon.Top + 12);
                        var b = ControlPanel.Placement(mon, wa, anchor, size, sc);
                        if (!wa.Contains(b) || b.Top < anchor.Y)
                        {
                            Check(false, $"placement inside {mon} at {anchor} x{sc}: {b}");
                            goto placed;
                        }
                    }
            Check(true, "placement: below the menu bar, inside the working area, on all 4 monitors, edges and centre, 100/150 %");
            placed:
            var tall = new Fake();
            using (var t = new PanelRenderer(Source(tall, art), dark: true) { S = 1.5f, SettingsOpen = true })
            {
                t.Layout();
                float full = t.PixelSize.Height;
                t.Compact = true; t.Layout();
                Check(full > 1080 - 30 - 24 && t.PixelSize.Height < 1080 - 30 - 24 && t.Find("set:3") != null && t.Find("media:vol") == null,
                      $"settings open at 150 %: {full:0} px compacts to {t.PixelSize.Height} px (fits 1080) and keeps Quit");
            }
            var bottom = ControlPanel.Placement(monitors[0], new Rectangle(0, 0, 3440, 1392), new Point(3300, 1420), new Size(344, 560), 1f);
            Check(bottom.Bottom <= 1392 && bottom.Right <= 3440, "a click on a bottom taskbar opens above it");
        }
        catch (Exception e) { Console.WriteLine("FAIL (exception) " + e); fails++; }
        Console.WriteLine(fails == 0 ? "panel-selftest: OK" : $"panel-selftest: {fails} FAILED");
        Console.Out.Flush();
        return fails == 0 ? 0 : 1;
    }

    static PanelSource Source(Fake f, Image art)
    {
        var core = new PanelModule();
        core.Toggles.Add(new PanelToggle
        {
            Order = 40, Glyph = PanelGlyph.Ring, Title = "Play Sound", Tint = PanelTheme.Orange,
            Status = () => !f.Connected ? "Not connected" : f.Ringing ? "Ringing…" : "Find your Fold",
            On = () => f.Ringing && f.Connected, Enabled = () => f.Connected, Click = () => f.Ringing = !f.Ringing, Tip = () => "Play Sound",
        });
        core.Settings.Add(new PanelAction { Order = 10, Glyph = PanelGlyph.Add, Title = "Pair a Phone…", Click = () => f.Pairs++ });
        core.Settings.Add(new PanelAction { Order = 20, Glyph = PanelGlyph.Delete, Title = "Forget Paired Phones", Click = () => { }, Enabled = () => f.Paired });
        core.Settings.Add(new PanelAction { Order = 100, Glyph = PanelGlyph.Power, Title = "Quit FoldLink", Click = () => { } });

        var camera = new PanelModule();
        camera.Toggles.Add(new PanelToggle
        {
            Order = 10, Glyph = PanelGlyph.Video, Title = "Fold Webcam", Status = () => f.Webcam ? "On" : "Off", On = () => f.Webcam,
            Click = () => f.Webcam = !f.Webcam, Tip = () => "Use Fold as Webcam",
        });
        camera.Actions.Add(new PanelAction { Order = 30, Glyph = PanelGlyph.Camera, Title = "Take Photo…", Click = () => { } });

        var display = new PanelModule();   // Fold Display (DisplayFeature.cs)
        display.Toggles.Add(new PanelToggle
        {
            Order = 15, Glyph = PanelGlyph.Monitor, Title = "Fold Display", Status = () => f.Connected ? "On" : "Not connected",
            On = () => f.Connected, Enabled = () => f.Connected, Click = () => { }, Tip = () => "Use the Fold as a display",
        });

        var desk = new PanelModule();
        desk.Toggles.Add(new PanelToggle
        {
            Order = 20, Glyph = PanelGlyph.Moon, Title = "Desk Mode", Tint = PanelTheme.Indigo,
            Status = () => f.Connected ? "At desk · Quiet" : "Not connected", On = () => f.Connected, Enabled = () => f.Connected, Click = () => { },
        });

        var deck = new PanelModule();
        deck.Toggles.Add(new PanelToggle
        {
            Order = 30, Glyph = PanelGlyph.Mouse, Title = "Control Deck", Status = () => f.Deck ? "Input allowed" : "Input off",
            On = () => f.Deck, Click = () => f.Deck = !f.Deck,
        });
        deck.Settings.Add(new PanelAction { Order = 30, Glyph = PanelGlyph.Edit, Title = "Edit Deck Shortcuts…", Click = () => { } });

        var media = new PanelModule
        {
            Media = new PanelMedia
            {
                State = () => !f.Connected
                    ? new PanelNowPlaying(false, false, "", "", "", false, 0, null, "Fold not connected", null)
                    : !f.Active
                        ? new PanelNowPlaying(false, false, "", "", "", false, 0, null, "Nothing playing on Fold", "Grant notification access on the Fold")
                        : new PanelNowPlaying(true, true, "Midnight City", "M83 — Hurry Up, We're Dreaming", "Spotify", f.Playing, f.Vol, art, "", null),
                Command = c => f.LastCommand = c,
                SetVolume = v => f.LastVolume = v,
            },
        };
        var send = new PanelModule();
        send.Actions.Add(new PanelAction { Order = 10, Glyph = PanelGlyph.Send, Title = "Send Files to Fold…", Click = () => { } });
        var handoff = new PanelModule();
        handoff.Actions.Add(new PanelAction { Order = 20, Glyph = PanelGlyph.Handoff, Title = "Continue on Fold", Hint = () => "Ctrl+Alt+H", Click = () => { } });

        return new PanelSource
        {
            Header = () => !f.Paired ? new PanelHeader(false, false, "No phone paired", "Link your Fold to this PC", null, false)
                         : !f.Connected ? new PanelHeader(true, false, "Fold not connected", "Open CustomGalaxy Companion on the Fold", null, false)
                         : new PanelHeader(true, true, "Galaxy Z Fold8 Ultra", "Connected · 192.168.1.42", f.Battery, f.Charging),
            Pair = () => f.Pairs++,
            Modules = new[] { core, deck, desk, media, send, handoff, camera, display },
        };
    }

    /// The panel on a wallpaper-like backdrop with a soft shadow and rounded corners (as DWM shows it).
    static void Save(PanelRenderer r, bool dark, string path)
    {
        var size = r.PixelSize;
        using var panel = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);   // GDI text keeps alpha intact on 24 bpp
        using (var g = Graphics.FromImage(panel)) r.Paint(g);
        int m = (int)(40 * r.S);
        using var canvas = new Bitmap(size.Width + 2 * m, size.Height + 2 * m, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var all = new Rectangle(0, 0, canvas.Width, canvas.Height);
            using (var bg = new LinearGradientBrush(all, dark ? Color.FromArgb(24, 34, 64) : Color.FromArgb(120, 170, 230),
                                                         dark ? Color.FromArgb(70, 30, 60) : Color.FromArgb(240, 190, 170), 35f))
                g.FillRectangle(bg, all);
            var rect = new RectangleF(m, m, size.Width, size.Height);
            for (int i = 12; i >= 1; i--)
            {
                using var sh = new SolidBrush(Color.FromArgb(dark ? 10 : 7, 0, 0, 0));
                using var sp = PanelRenderer.Rounded(RectangleF.Inflate(new RectangleF(rect.X, rect.Y + 6 * r.S, rect.Width, rect.Height), i * 1.5f * r.S, i * 1.5f * r.S), (12 + i * 1.5f) * r.S);
                g.FillPath(sh, sp);
            }
            using var tb = new TextureBrush(panel, WrapMode.Clamp);
            tb.TranslateTransform(m, m);
            using var p = PanelRenderer.Rounded(rect, 12 * r.S);
            g.FillPath(tb, p);
            using var border = new Pen(dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0), 1);
            g.DrawPath(border, p);
        }
        canvas.Save(path, ImageFormat.Png);
    }

    static Bitmap MakeArt()
    {
        var b = new Bitmap(160, 160);
        using var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, 160, 160), Color.FromArgb(255, 94, 58), Color.FromArgb(88, 86, 214), 45f))
            g.FillRectangle(bg, 0, 0, 160, 160);
        using var w = new SolidBrush(Color.FromArgb(200, 255, 255, 255));
        g.FillEllipse(w, 45, 45, 70, 70);
        using var d = new SolidBrush(Color.FromArgb(120, 20, 20, 40));
        g.FillEllipse(d, 70, 70, 20, 20);
        return b;
    }
}
