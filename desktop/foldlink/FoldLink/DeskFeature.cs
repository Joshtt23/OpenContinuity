// Item #6 Desk mode, PC half: tells the Fold whether the owner is at this PC, so the phone can go quiet.
//   present = link connected AND session unlocked AND last keyboard/mouse input less than 5 minutes ago.
//   PC -> phone  desk.state{present, why: active|locked|idle}   on connect, on every change, and every 60 s (heartbeat)
//   phone -> PC  desk.phone{enabled, quiet, mode: dnd|vibrate}   shown as a disabled status line in the tray menu
// Read-only on the PC: it only reads the lock state (WTS / SessionSwitch) and the last-input time (GetLastInputInfo).
//   FoldLink.exe --selftest-desk   prints the live presence and checks the decision logic (no mutex, no server port)
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace FoldLink;

/// The decision logic, kept pure for --selftest-desk.
static class DeskPresence
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(10);

    public readonly record struct State(bool Present, string Why);

    public static State Compute(bool connected, bool locked, TimeSpan idle) =>
        !connected ? new(false, "disconnected")
        : locked ? new(false, "locked")
        : idle >= IdleLimit ? new(false, "idle")
        : new(true, "active");

    /// Send on connect (nothing sent yet), on any change (presence or reason), and when the heartbeat is due.
    public static bool ShouldSend(bool connected, State? lastSent, State now, DateTime lastSentAt, DateTime clock) =>
        connected && (lastSent != now || clock - lastSentAt >= Heartbeat);

    /// The tray status line.
    public static string MenuText(bool connected, State now, bool? phoneEnabled, bool phoneQuiet, string? phoneMode)
    {
        if (!connected) return "Desk mode: Fold not connected";
        string where = now.Present ? "at the desk" : $"away ({now.Why})";
        if (phoneEnabled == false) return "Desk mode: off on the Fold";
        if (phoneQuiet) return $"Desk mode: {where}, Fold on {(phoneMode == "vibrate" ? "Vibrate" : "Do Not Disturb")}";
        return $"Desk mode: {where}";
    }
}

/// Read-only system probes.
static class DeskSystem
{
    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr memory);

    /// Time since the last keyboard/mouse input in this session.
    public static TimeSpan Idle()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));   // wraps with the tick count
    }

    /// Is this session locked? null = unknown. WTSSessionInfoEx (Windows 8+; the flag is inverted only on Windows 7).
    public static bool? IsLocked()
    {
        const int WTSSessionInfoEx = 25, WTS_CURRENT_SESSION = -1;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, WTS_CURRENT_SESSION, WTSSessionInfoEx, out var buf, out int bytes)) return null;
        try
        {
            // WTSINFOEXW { DWORD Level; union (8-aligned) { WTSINFOEX_LEVEL1_W { ULONG SessionId; INT SessionState; LONG SessionFlags; ... } } }
            if (bytes < 20 || Marshal.ReadInt32(buf, 0) != 1) return null;
            return Marshal.ReadInt32(buf, 16) switch { 0 => true, 1 => false, _ => null };   // WTS_SESSIONSTATE_LOCK / UNLOCK
        }
        finally { WTSFreeMemory(buf); }
    }
}

sealed class DeskFeature : IFeature
{
    public IReadOnlyCollection<string> Types { get; } = new[] { "desk.phone" };

    FeatureHost? _host;
    readonly ToolStripMenuItem _line = new("Desk mode") { Enabled = false };
    System.Windows.Forms.Timer? _timer;
    bool _locked;
    DeskPresence.State? _lastSent;
    DateTime _lastSentAt = DateTime.MinValue;
    bool _sending;
    int _gen;   // bumped per connection, so a send from the previous link doesn't count for this one
    bool? _phoneEnabled; bool _phoneQuiet; string? _phoneMode;

    public void Attach(FeatureHost host)
    {
        _host = host;
        _locked = DeskSystem.IsLocked() ?? false;   // FoldLink starts at sign-in: assume unlocked if unknown
        SystemEvents.SessionSwitch += OnSessionSwitch;
        _timer = new System.Windows.Forms.Timer { Interval = (int)DeskPresence.Poll.TotalMilliseconds };
        _timer.Tick += (_, _) =>
        {
            _locked = DeskSystem.IsLocked() ?? _locked;   // in case a SessionSwitch event was missed
            Evaluate();
        };
        _timer.Start();
        Evaluate();
    }

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        // raised on the SystemEvents thread
        _host?.Ui.BeginInvoke(() =>
        {
            _locked = e.Reason switch
            {
                SessionSwitchReason.SessionLock => true,
                SessionSwitchReason.SessionUnlock => false,
                _ => DeskSystem.IsLocked() ?? _locked,   // connect/disconnect/logon: ask again
            };
            Evaluate();
        });
    }

    public void OnConnected(string phone) { _gen++; _lastSent = null; _lastSentAt = DateTime.MinValue; Evaluate(); }

    public void OnDisconnected() { _gen++; _lastSent = null; _lastSentAt = DateTime.MinValue; _phoneEnabled = null; _phoneQuiet = false; _phoneMode = null; Evaluate(); }

    public void OnMessage(JsonObject m)
    {
        if (m["t"]?.GetValue<string>() != "desk.phone") return;
        try
        {
            _phoneEnabled = m["enabled"]?.GetValue<bool>();
            _phoneQuiet = m["quiet"]?.GetValue<bool>() ?? false;
            string? mode = m["mode"]?.GetValue<string>();
            _phoneMode = mode is "dnd" or "vibrate" ? mode : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return; }   // wrong JSON types
        Evaluate();
    }

    public IEnumerable<ToolStripItem>? MenuItems() => new ToolStripItem[] { _line };

    // ---- [panel] status-only tile: desk mode is switched on the Fold, the PC only reports presence ----

    DeskPresence.State _now = new(false, "disconnected");

    public PanelModule? Panel()
    {
        var m = new PanelModule();
        m.Toggles.Add(new PanelToggle
        {
            Order = 20, Glyph = PanelGlyph.Moon, Title = "Desk Mode", Tint = PanelTheme.Indigo,
            Status = PanelStatus,
            On = () => _host?.Connected == true && _phoneEnabled != false && _now.Present,
            Enabled = () => _host?.Connected == true,
            // no PC-side switch exists in the protocol: say where it is set
            Click = () => MacToast.Notify(null, PanelGlyph.Moon, "Desk Mode is set on the Fold", "CustomGalaxy Companion > Desk mode", tint: PanelTheme.Indigo),
            Tip = () => _line.Text + ". Turned on and off on the Fold (CustomGalaxy Companion > Desk mode).",
        });
        return m;
    }

    string PanelStatus()
    {
        if (_host?.Connected != true) return "Not connected";
        if (_phoneEnabled == false) return "Off on the Fold";
        if (!_now.Present) return "Away · " + _now.Why;
        if (_phoneQuiet) return _phoneMode == "vibrate" ? "At desk · Vibrate" : "At desk · Quiet";
        return "At the desk";
    }

    void Evaluate()
    {
        if (_host == null) return;
        bool connected = _host.Connected;
        var now = DeskPresence.Compute(connected, _locked, DeskSystem.Idle());
        string text = DeskPresence.MenuText(connected, now, _phoneEnabled, _phoneQuiet, _phoneMode);
        if (text != _line.Text || now != _now) { _line.Text = text; _now = now; _host.NotifyPanel(); }   // [panel]
        if (_sending || !DeskPresence.ShouldSend(connected, _lastSent, now, _lastSentAt, DateTime.UtcNow)) return;
        SendState(now);
    }

    /// Records the state as sent only once the link accepted it; otherwise the next 10 s tick retries.
    async void SendState(DeskPresence.State now)
    {
        _sending = true;
        int gen = _gen;
        try
        {
            bool ok = await _host!.Send(new JsonObject { ["t"] = "desk.state", ["present"] = now.Present, ["why"] = now.Why });
            if (!ok || gen != _gen) return;
            if (_lastSent != now) Paths.Log($"desk: {(now.Present ? "present" : "away")} ({now.Why})");
            _lastSent = now; _lastSentAt = DateTime.UtcNow;
        }
        catch (Exception e) { Paths.Log("desk: send failed: " + e.Message); }
        finally { _sending = false; }
    }

    // ---- FoldLink.exe --selftest-desk ----

    [DllImport("kernel32.dll")] static extern bool AttachConsole(int processId);
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int handle);

    /// Read-only: no mutex, no server, no log file, no messages sent. Exit code 0 = all checks passed.
    public static int SelfTest()
    {
        IntPtr h = GetStdHandle(-11);
        if (h == IntPtr.Zero || h == new IntPtr(-1)) AttachConsole(-1);   // WinExe started from a console without redirection
        var o = Console.Out;
        bool? locked = DeskSystem.IsLocked();
        var idle = DeskSystem.Idle();
        var live = DeskPresence.Compute(true, locked ?? false, idle);
        o.WriteLine($"locked: {(locked is bool b ? (b ? "yes" : "no") : "unknown (assumed no)")}");
        o.WriteLine($"idle: {idle.TotalSeconds:0} s (limit {DeskPresence.IdleLimit.TotalSeconds:0} s)");
        o.WriteLine($"presence if connected: present={live.Present.ToString().ToLowerInvariant()} why={live.Why}");

        int fails = 0;
        void Check(string name, bool ok) { o.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}"); if (!ok) fails++; }
        var five = DeskPresence.IdleLimit;
        var active = new DeskPresence.State(true, "active");
        var lockedS = new DeskPresence.State(false, "locked");
        var t0 = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        Check("connected, unlocked, recent input -> present", DeskPresence.Compute(true, false, TimeSpan.FromSeconds(10)) == active);
        Check("locked -> away(locked)", DeskPresence.Compute(true, true, TimeSpan.Zero) == lockedS);
        Check("idle 4:59 -> present", DeskPresence.Compute(true, false, five - TimeSpan.FromSeconds(1)).Present);
        Check("idle 5:00 -> away(idle)", DeskPresence.Compute(true, false, five) == new DeskPresence.State(false, "idle"));
        Check("not connected -> away(disconnected)", DeskPresence.Compute(false, false, TimeSpan.Zero) == new DeskPresence.State(false, "disconnected"));
        Check("locked wins over idle", DeskPresence.Compute(true, true, five * 2).Why == "locked");
        Check("send on connect", DeskPresence.ShouldSend(true, null, active, DateTime.MinValue, t0));
        Check("no send while unchanged < 60 s", !DeskPresence.ShouldSend(true, active, active, t0, t0.AddSeconds(59)));
        Check("heartbeat at 60 s", DeskPresence.ShouldSend(true, active, active, t0, t0.AddSeconds(60)));
        Check("send on change", DeskPresence.ShouldSend(true, active, lockedS, t0, t0.AddSeconds(1)));
        Check("send on reason change", DeskPresence.ShouldSend(true, lockedS, new(false, "idle"), t0, t0.AddSeconds(1)));
        Check("never send when not connected", !DeskPresence.ShouldSend(false, null, active, DateTime.MinValue, t0));
        Check("menu: quiet DND", DeskPresence.MenuText(true, active, true, true, "dnd") == "Desk mode: at the desk, Fold on Do Not Disturb");
        Check("menu: off on phone", DeskPresence.MenuText(true, lockedS, false, false, null) == "Desk mode: off on the Fold");
        Check("menu: not connected", DeskPresence.MenuText(false, active, null, false, null) == "Desk mode: Fold not connected");
        o.WriteLine(fails == 0 ? "selftest-desk: OK" : $"selftest-desk: {fails} FAILED");
        o.Flush();
        return fails == 0 ? 0 : 1;
    }
}
