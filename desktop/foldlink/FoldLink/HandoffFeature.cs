// Item H "DIY Handoff".
//   phone -> PC: handoff.url{url, title?} opens in the default browser (http/https only); handoff.text{text} goes to
//               the clipboard; files come through the transfer engine (SendToFoldFeature) into Downloads.
//   PC -> phone: "Continue on Fold" (tray item, Ctrl+Alt+H): reads the URL of the browser window in front through UI
//               Automation (BrowserUrl.cs) and sends handoff.url{url, title}.
// Toasts appear on the monitor where it happened (pointer for incoming, the browser window's monitor for outgoing).
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace FoldLink;

sealed class HandoffFeature : IFeature
{
    public const int MaxTextBytes = 512 * 1024;
    public IReadOnlyCollection<string> Types { get; } = new[] { "handoff.url", "handoff.text" };

    FeatureHost _host = null!;
    HotkeyWindow? _hotkey;
    readonly ToolStripMenuItem _item = new("Continue on Fold");
    // the tray menu takes the foreground, so remember the last browser window that was in front
    IntPtr _lastBrowser; long _lastBrowserAt; bool _browserInFront;
    WinEventProc? _onForeground; IntPtr _hook;

    public void Attach(FeatureHost host)
    {
        _host = host;
        _item.Click += (_, _) => ContinueFromMenu();
        _hotkey = new HotkeyWindow(() => _ = ContinueOnFold(GetForegroundWindow(), fromHotkey: true));
        if (_hotkey.Registered) _item.ShortcutKeyDisplayString = "Ctrl+Alt+H";
        else { _item.ShortcutKeyDisplayString = "(hotkey unavailable)"; Paths.Log("handoff: Ctrl+Alt+H is taken by another app"); }

        _onForeground = (_, _, hwnd, _, _, _, _) =>
        {
            // stamped when a browser comes to the front and again when it stops being in front (the tray menu or the
            // control panel taking the foreground), so "within 15 s" counts from when it was last in front
            bool browser = BrowserUrl.IsBrowser(hwnd);
            if (browser) _lastBrowser = hwnd;
            if (browser || _browserInFront) _lastBrowserAt = Environment.TickCount64;
            _browserInFront = browser;
        };
        _hook = SetWinEventHook(3 /* EVENT_SYSTEM_FOREGROUND */, 3, IntPtr.Zero, _onForeground, 0, 0, 0 /* OUTOFCONTEXT */);
    }

    public IEnumerable<ToolStripItem>? MenuItems() => new ToolStripItem[] { _item };

    /// From the tray menu or the control panel: those take the foreground, so fall back to the last browser in front.
    void ContinueFromMenu()
    {
        IntPtr hwnd = BrowserUrl.IsBrowser(GetForegroundWindow()) ? GetForegroundWindow()
                    : Environment.TickCount64 - _lastBrowserAt < 15_000 ? _lastBrowser : IntPtr.Zero;
        _ = ContinueOnFold(hwnd, fromHotkey: false);
    }

    /// [panel] "Continue on Fold" in the control panel's actions, with the hotkey as its hint.
    public PanelModule? Panel()
    {
        var m = new PanelModule();
        m.Actions.Add(new PanelAction
        {
            Order = 20, Glyph = PanelGlyph.Handoff, Title = "Continue on Fold", Click = ContinueFromMenu,
            Hint = () => _hotkey?.Registered == true ? "Ctrl+Alt+H" : null,
            Tip = () => "Open the browser tab in front on the Fold" + (_hotkey?.Registered == true ? " (Ctrl+Alt+H)" : ""),
        });
        return m;
    }

    // ------------------------------------------------------------------ phone -> PC (UI thread)

    // Any app on the phone can use the share target, so links from the Fold never open faster than one per 3 s;
    // extra ones become a toast with an Open button (accepted risk: research/continuity/handoff-options-2026-12-03.md).
    const long AutoOpenGapMs = 3000;
    long _lastAutoOpen = -AutoOpenGapMs;

    public void OnMessage(JsonObject m)
    {
        var screen = Monitors.ForPointer();
        switch (Str(m, "t"))
        {
            case "handoff.url":
            {
                string? url = HandoffUrl.Normalize(Str(m, "url"));
                string title = Clean(Str(m, "title"), 120);
                if (url == null) { Paths.Log("handoff: refused a URL that isn't http/https"); return; }
                string line = title.Length > 0 ? title : new Uri(url).Host;
                long now = Environment.TickCount64;
                if (now - _lastAutoOpen < AutoOpenGapMs)
                {
                    MacToast.Notify(screen, MacGlyph.Link, "Link from Fold", line, "Open", () => Open(url));
                    Paths.Log("handoff: link from the Fold held back (rate limit)");
                    return;
                }
                _lastAutoOpen = now;
                if (Open(url)) MacToast.Notify(screen, MacGlyph.Link, "Opened link from Fold", line);
                break;
            }
            case "handoff.text":
            {
                string? text = Str(m, "text");
                if (string.IsNullOrEmpty(text) || System.Text.Encoding.UTF8.GetByteCount(text) > MaxTextBytes) return;
                bool copied = false;
                for (int i = 0; i < 5 && !copied; i++)
                {
                    try { Clipboard.SetDataObject(PrivateText(text), true); copied = true; }   // UI thread = STA
                    catch (ExternalException) { Thread.Sleep(50); }                             // clipboard busy
                }
                // the text itself is not shown (it may be a password or a code)
                if (copied) MacToast.Notify(screen, MacGlyph.Copy, "Copied from Fold", text.Length == 1 ? "1 character" : $"{text.Length:N0} characters");
                Paths.Log(copied ? $"handoff: copied {text.Length} characters from the Fold" : "handoff: clipboard busy");
                break;
            }
        }
    }

    static bool Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); Paths.Log("handoff: opened a link from the Fold"); return true; }
        catch (Exception e) { Paths.Log("handoff: open failed: " + e.Message); return false; }
    }

    /// Text for the clipboard that stays out of Clipboard History, cloud clipboard sync and clipboard monitors
    /// (so Phone Link doesn't send it straight back to the phone). Documented clipboard formats.
    static DataObject PrivateText(string text)
    {
        var d = new DataObject();
        d.SetText(text, TextDataFormat.UnicodeText);
        d.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[] { 0, 0, 0, 0 }));
        d.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
        d.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
        return d;
    }

    // ------------------------------------------------------------------ PC -> phone

    async Task ContinueOnFold(IntPtr hwnd, bool fromHotkey)
    {
        var screen = hwnd != IntPtr.Zero ? Monitors.ForWindow(hwnd) : fromHotkey ? Monitors.ForForeground() : Monitors.ForPointer();
        if (!_host.Connected)
        {
            MacToast.Notify(screen, MacGlyph.Phone, "Fold not connected", "Open the Companion app on the Fold.", tint: MacToast.Orange);
            return;
        }
        BrowserUrl.Result? r = null;
        if (hwnd != IntPtr.Zero && BrowserUrl.IsBrowser(hwnd))
        {
            try { r = await Task.Run(() => BrowserUrl.Read(hwnd)).WaitAsync(TimeSpan.FromSeconds(4)); }
            catch (Exception e) { Paths.Log("handoff: reading the address bar failed: " + e.Message); }
        }
        string? url = HandoffUrl.Normalize(r?.Url);
        if (url == null)
        {
            MacToast.Notify(screen, MacGlyph.Warning, "No browser tab in front", "Bring an Edge, Chrome or Firefox window forward.", tint: MacToast.Orange);
            return;
        }
        if (HandoffUrl.IsLoopback(url))
        {
            MacToast.Notify(screen, MacGlyph.Warning, "Not a link the Fold can open", "It points at this PC (localhost).", tint: MacToast.Orange);
            return;
        }
        string title = Clean(r!.Title, 200);
        var msg = new JsonObject { ["t"] = "handoff.url", ["url"] = url };
        if (title.Length > 0) msg["title"] = title;
        bool sent = await _host.Send(msg);
        if (sent) MacToast.Notify(screen, MacGlyph.Phone, $"Sent to {_host.Link.PhoneName ?? "Fold"}", title.Length > 0 ? title : new Uri(url).Host, tint: MacToast.Green);
        else MacToast.Notify(screen, MacGlyph.Phone, "Fold not connected", "The link dropped. Try again.", tint: MacToast.Orange);
        Paths.Log(sent ? "handoff: sent a tab to the Fold" : "handoff: send failed");
    }

    static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var one = new string(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return one.Length > max ? one[..(max - 1)] + "…" : one;
    }
    static string? Str(JsonObject m, string k) => SafeJson.Str(m, k);

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    /// RegisterHotKey on a hidden window (Ctrl+Alt+H).
    sealed class HotkeyWindow : NativeWindow
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
        const int WM_HOTKEY = 0x312, Id = 0x4846;
        const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_NOREPEAT = 0x4000;
        readonly Action _pressed;
        public bool Registered { get; }

        public HotkeyWindow(Action pressed)
        {
            _pressed = pressed;
            CreateHandle(new CreateParams { Caption = "FoldLink Handoff hotkey" });
            Registered = RegisterHotKey(Handle, Id, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.H);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && (int)m.WParam == Id) _pressed();
            base.WndProc(ref m);
        }
    }
}

/// Address-bar text -> an absolute http(s) URL, or null. Pure; tested by --selftest-handoff.
static class HandoffUrl
{
    public const int MaxLength = 8192;
    static readonly string[] LocalSuffixes = { ".local", ".lan", ".home", ".home.arpa", ".internal", ".localdomain" };

    public static string? Normalize(string? raw)
    {
        if (raw == null) return null;
        string s = raw.Trim();
        if (s.Length == 0 || s.Length > MaxLength || s.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return null;   // search text
        int colon = s.IndexOf(':');
        bool hasScheme = s.Contains("://") || (colon > 0 && s[..colon].All(char.IsAsciiLetter) && !LooksLikeHostPort(s));
        if (!hasScheme)
        {
            // Chromium shows "example.com/path" without the scheme
            string host = HostOf(s.Split('/', '?', '#')[0]);
            if (!IsHostName(host)) return null;
            // devices on the home network rarely have TLS: IP literals, single-label names, .local/.lan -> http
            s = (IsLocalName(host) ? "http://" : "https://") + s;
        }
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrEmpty(u.Host) || !string.IsNullOrEmpty(u.UserInfo)) return null;
        return u.AbsoluteUri;
    }

    /// localhost / loopback: means "this PC", useless on the phone.
    public static bool IsLoopback(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        string h = u.Host.Trim('[', ']');
        if (h.Equals("localhost", StringComparison.OrdinalIgnoreCase) || h.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return System.Net.IPAddress.TryParse(h, out var ip) &&
               (System.Net.IPAddress.IsLoopback(ip) || ip.Equals(System.Net.IPAddress.Any) || ip.Equals(System.Net.IPAddress.IPv6Any));
    }

    // "[fe80::1]:8080" -> "[fe80::1]"; "nas.local:5000" -> "nas.local"
    static string HostOf(string hostPort)
    {
        if (hostPort.StartsWith('[')) { int end = hostPort.IndexOf(']'); return end > 0 ? hostPort[..(end + 1)] : hostPort; }
        int c = hostPort.LastIndexOf(':');
        return c > 0 ? hostPort[..c] : hostPort;
    }

    static bool IsHostName(string h)
    {
        if (h.Length == 0 || h.Length > 253) return false;
        if (h.StartsWith('[')) return h.EndsWith(']') && System.Net.IPAddress.TryParse(h[1..^1], out _);
        if (h.All(c => char.IsAsciiDigit(c) || c == '.'))   // only "1.2.3.4", not "123" or "1.2"
            return h.Count(c => c == '.') == 3 && System.Net.IPAddress.TryParse(h, out _);
        return h.Split('.').All(l => l.Length is > 0 and <= 63 && l[0] != '-' && l[^1] != '-' && l.All(c => char.IsLetterOrDigit(c) || c == '-'));
    }

    static bool IsLocalName(string h) =>
        h.StartsWith('[') || System.Net.IPAddress.TryParse(h, out _) || !h.Contains('.') ||
        LocalSuffixes.Any(x => h.EndsWith(x, StringComparison.OrdinalIgnoreCase));

    // "localhost:8080/x" or "example.com:443" (a port, not a scheme)
    static bool LooksLikeHostPort(string s)
    {
        int colon = s.IndexOf(':');
        string after = s[(colon + 1)..];
        int end = after.IndexOfAny(new[] { '/', '?', '#' });
        string port = end < 0 ? after : after[..end];
        return port.Length is > 0 and <= 5 && port.All(char.IsAsciiDigit);
    }
}
