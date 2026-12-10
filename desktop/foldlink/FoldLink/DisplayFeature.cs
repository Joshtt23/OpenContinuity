// "Fold Display": a control panel toggle that turns the Fold's inner screen into a PC monitor and back.
//   On:  display.start{hostUuid, hostName, appUuid, appName} -> the phone opens Artemis straight into Apollo's
//        "Desktop" app (Companion DisplayFeature.kt). Apollo's session hook then attaches the virtual monitor.
//   Off: Apollo's local web API ends the app (ApolloWeb.CloseApp, pinned TLS, login from the apollo-web secret); the
//        hook detaches the monitor. Before the stream is up, Off just cancels (display.cancel).
//   State: "on" = the Virtual Display Driver monitor is attached to the desktop (checked every 2 s; EnumDisplayDevices
//        is cheap and needs no login, and the attach/detach is exactly what the session hook does on start/end).
// Phone -> PC: display.state{state: starting|needs_tap|failed, why}. See docs/protocol/foldlink.md.
using System.Text.Json.Nodes;

namespace FoldLink;

/// The toggle's logic, without WinForms (DisplaySelfTest drives it with fakes). Call from one thread at a time.
sealed class DisplayController
{
    public required Func<JsonObject, Task<bool>> Send { get; init; }
    public required Func<bool> PhoneConnected { get; init; }
    public required Func<bool> MonitorAttached { get; init; }
    public required Func<ApolloInfo> ReadApollo { get; init; }
    /// The apollo-web secret's JSON, or null when it was never stored.
    public required Func<string?> ReadSecret { get; init; }
    public required Func<ApolloInfo, IApolloCloser> Web { get; init; }
    public Func<DateTime> Now { get; init; } = () => DateTime.UtcNow;

    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(90), StopTimeout = TimeSpan.FromSeconds(20),
                                    FailedShown = TimeSpan.FromMinutes(2);

    enum Phase { Idle, Starting, NeedsTap, Stopping, Failed }
    Phase _phase = Phase.Idle;
    string _why = "";
    DateTime _since;
    bool _attached, _busy;
    IApolloCloser? _web;

    public bool On => _attached;
    public bool Enabled => !_busy && (_attached || _phase is Phase.Starting or Phase.NeedsTap || PhoneConnected());

    public string Status => _attached
        ? _phase switch { Phase.Stopping => "Turning off…", Phase.Failed => FailText(_why), _ => "On" }
        : _phase switch
        {
            Phase.Starting => "Starting…",
            Phase.NeedsTap => _why is "locked" or "screen_off" ? "Unlock the Fold" : _why == "notifications_off" ? "Open Artemis" : "Tap on the Fold",
            Phase.Stopping => "Turning off…",
            Phase.Failed => FailText(_why),
            _ => PhoneConnected() ? "Off" : "Not connected",
        };

    public string Tip => _phase == Phase.Failed ? FailTip(_why)
        : _phase == Phase.NeedsTap ? _why == "notifications_off"
            ? "The Fold couldn't show its notification (notifications off): open Artemis and start Desktop by hand"
            : "Unlock the Fold and tap the \"use the Fold as a display\" notification"
        : _attached ? "Use the Fold as a display: click to end the stream (the Fold monitor is detached)"
        : "Use the Fold as a display: opens Artemis on the Fold straight into Apollo's Desktop (inner screen as a second monitor)";

    static string FailText(string why) => why switch
    {
        "in_call" => "On a call",
        "not_installed" => "Artemis missing",
        "no_secret" or "bad_secret" => "Set Apollo login",
        "login_failed" => "Apollo login failed",
        "cert_mismatch" => "Apollo cert changed",
        "not_apollo" => "Apollo not verified",
        "bad_request" => "Bad Apollo data",
        "unreachable" => "Apollo not running",
        "apollo_missing" => "Apollo not found",
        "timeout" => "Didn't start",
        "still_on" => "Still on",
        "not_connected" => "Not connected",
        _ => "Failed",
    };

    static string FailTip(string why) => why switch
    {
        "in_call" => "The Fold is on a call: Fold Display never starts during a call",
        "not_installed" => "Artemis (com.limelight.noir) is not installed on the Fold, or its launch entry changed",
        "no_secret" => "Turning off needs Apollo's web UI login: run scripts\\set-secret.ps1 apollo-web and paste {\"user\":\"<Apollo web UI username>\",\"password\":\"<its password>\"}",
        "bad_secret" => "The apollo-web secret is not {\"user\":\"...\",\"password\":\"...\"}: store it again with scripts\\set-secret.ps1 apollo-web",
        "login_failed" => "Apollo refused the login in the apollo-web secret: store the current web UI username/password again (scripts\\set-secret.ps1 apollo-web)",
        "cert_mismatch" => "Apollo's web UI certificate is not the one in its config\\credentials\\cacert.pem: refused (pinned)",
        "not_apollo" => "The web UI port is not served by ApolloService's process (service stopped, or another program on the port): the login was not sent",
        "bad_request" => "The Fold refused the start request (Apollo's host id or app name is not usable); see foldlink.log",
        "unreachable" => "Apollo's web UI (https://localhost:47990) did not answer: is ApolloService running?",
        "apollo_missing" => "Apollo's config (C:\\Program Files\\Apollo\\config) could not be read; see foldlink.log",
        "timeout" => "No stream reached the Fold in time: check Artemis on the Fold (paired with Apollo? PC online?)",
        "still_on" => "Apollo ended the app but the Fold monitor is still attached; end the stream in Artemis",
        "not_connected" => "The Fold is not connected to FoldLink",
        _ => "Fold Display failed; see foldlink.log",
    };

    /// Re-reads the monitor and applies timeouts. Returns true when what the tile shows changed.
    public bool Tick()
    {
        string before = Status + "|" + On + "|" + Enabled;
        bool was = _attached;
        _attached = MonitorAttached();
        var now = Now();
        if (_attached && !was && _phase is Phase.Starting or Phase.NeedsTap or Phase.Failed)
        {
            if (_phase == Phase.NeedsTap) _ = Send(new JsonObject { ["t"] = "display.cancel" });   // up without the tap: drop the notification
            Set(Phase.Idle, "");
        }
        else if (!_attached && was && _phase is Phase.Stopping or Phase.Failed) Set(Phase.Idle, "");   // ended (here or in Artemis)
        else if (_phase is Phase.Starting or Phase.NeedsTap && now - _since > StartTimeout)
        {
            _ = Send(new JsonObject { ["t"] = "display.cancel" });   // a late tap must not start a stream nobody waits for
            Set(Phase.Failed, "timeout");
        }
        else if (_phase == Phase.Stopping && !_busy && now - _since > StopTimeout)   // timed from Apollo's answer
            Set(_attached ? Phase.Failed : Phase.Idle, _attached ? "still_on" : "");
        else if (_phase == Phase.Failed && now - _since > FailedShown) Set(Phase.Idle, "");
        return before != Status + "|" + On + "|" + Enabled;
    }

    public async Task Toggle()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _attached = MonitorAttached();
            if (_attached) await TurnOff();
            else if (_phase is Phase.Starting or Phase.NeedsTap) { await Send(new JsonObject { ["t"] = "display.cancel" }); Set(Phase.Idle, ""); Log("cancelled"); }
            else await TurnOn();
        }
        finally { _busy = false; }
    }

    async Task TurnOn()
    {
        if (!PhoneConnected()) { Set(Phase.Failed, "not_connected"); return; }
        ApolloInfo a;
        try { a = ReadApollo(); }
        catch (Exception e) { Log("apollo config unreadable: " + e.Message); Set(Phase.Failed, "apollo_missing"); return; }
        var m = new JsonObject { ["t"] = "display.start", ["hostUuid"] = a.HostUuid, ["appName"] = a.AppName };
        if (PlainName(a.HostName)) m["hostName"] = a.HostName;   // only a fallback for Artemis: dropped if the phone would refuse it
        if (a.AppUuid != null) m["appUuid"] = a.AppUuid;
        if (!await Send(m)) { Set(Phase.Failed, "not_connected"); return; }
        Set(Phase.Starting, "");
        Log($"start sent (app {a.AppName})");
    }

    async Task TurnOff()
    {
        string? json;
        try { json = ReadSecret(); }
        catch (Exception e) { Log("apollo-web secret unreadable: " + e.GetType().Name); Set(Phase.Failed, "bad_secret"); return; }
        if (json == null) { Set(Phase.Failed, "no_secret"); return; }
        var login = ApolloLogin.Parse(json);
        if (login == null) { Set(Phase.Failed, "bad_secret"); return; }
        ApolloInfo a;
        try { a = ReadApollo(); }
        catch (Exception e) { Log("apollo config unreadable: " + e.Message); Set(Phase.Failed, "apollo_missing"); return; }
        Set(Phase.Stopping, "");
        IApolloCloser web;
        try { web = Closer(a); }
        catch (Exception e) { Log("apollo certificate unreadable: " + e.Message); Set(Phase.Failed, "apollo_missing"); return; }
        var r = await web.CloseApp(login);
        Log("close -> " + r);
        if (r == ApolloResult.Ok) Set(Phase.Stopping, "");   // the detach is timed from here
        else
            Set(Phase.Failed, r switch
            {
                ApolloResult.LoginFailed => "login_failed",
                ApolloResult.CertMismatch => "cert_mismatch",
                ApolloResult.NotApollo => "not_apollo",
                ApolloResult.Unreachable => "unreachable",
                _ => "error",
            });
    }

    /// One client (and its web session cookie) per Apollo port + certificate.
    IApolloCloser Closer(ApolloInfo a)
    {
        var w = Web(a);
        if (_web != null && _web.Key == w.Key) { w.Dispose(); return _web; }
        _web?.Dispose();
        return _web = w;
    }

    /// The phone's rule for names: 1..100 characters, no control characters.
    public static bool PlainName(string s) => s.Length is > 0 and <= 100 && !s.Any(char.IsControl);

    /// display.state from the phone.
    public void OnMessage(JsonObject m)
    {
        if (m["t"]?.GetValue<string>() != "display.state") return;
        string state = m["state"] is JsonValue s && s.TryGetValue(out string? st) ? st : "";
        string why = m["why"] is JsonValue w && w.TryGetValue(out string? wy) ? wy[..Math.Min(wy.Length, 40)] : "";
        Log($"phone: {state} {why}");
        if (_attached) return;   // the stream is already up
        if (_phase is not (Phase.Starting or Phase.NeedsTap)) return;   // stale (cancelled, or answered after a timeout)
        switch (state)
        {
            case "starting": Set(Phase.Starting, why); break;
            case "needs_tap": Set(Phase.NeedsTap, why); break;
            case "failed": Set(Phase.Failed, why); break;
        }
    }

    public void OnDisconnected()
    {
        if (_phase is Phase.Starting or Phase.NeedsTap) Set(Phase.Idle, "");
    }

    void Set(Phase p, string why) { _phase = p; _why = why; _since = Now(); }
    static void Log(string m) => Paths.Log("display: " + m);

    public void Dispose() { _web?.Dispose(); _web = null; }
}

/// ApolloWeb, or a fake in the self-test.
interface IApolloCloser : IDisposable
{
    string Key { get; }
    Task<ApolloResult> CloseApp(ApolloLogin login);
}

sealed class ApolloCloser : IApolloCloser
{
    readonly ApolloWeb _web;
    /// [isApollo]: only the self-test replaces the listener check.
    public ApolloCloser(ApolloInfo a, Func<bool>? isApollo = null) { using var cert = ApolloWeb.LoadCert(a.CertPath); _web = new ApolloWeb(a.WebPort, cert, isApollo); }
    public string Key => _web.Key;
    public Task<ApolloResult> CloseApp(ApolloLogin login) => _web.CloseApp(login);
    public void Dispose() => _web.Dispose();
}

sealed class DisplayFeature : IFeature
{
    public IReadOnlyCollection<string> Types { get; } = new[] { "display.state" };
    FeatureHost? _host;
    DisplayController? _c;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };

    public void Attach(FeatureHost host)
    {
        _host = host;
        _c = new DisplayController
        {
            Send = host.Send,
            PhoneConnected = () => host.Connected,
            MonitorAttached = VirtualMonitor.Attached,
            ReadApollo = () => ApolloConfig.Read(),
            ReadSecret = () => Secrets.Read(ApolloLogin.SecretName),
            Web = a => new ApolloCloser(a),
        };
        _c.Tick();
        _timer.Tick += (_, _) => { if (_c.Tick()) host.NotifyPanel(); };
        _timer.Start();
    }

    public void OnMessage(JsonObject m) { _c?.OnMessage(m); }
    public void OnConnected(string phone) => _host?.NotifyPanel();
    public void OnDisconnected() { _c?.OnDisconnected(); _host?.NotifyPanel(); }

    public PanelModule? Panel()
    {
        var m = new PanelModule { Opened = () => _c?.Tick() };
        m.Toggles.Add(new PanelToggle
        {
            Order = 15, Glyph = PanelGlyph.Monitor, Title = "Fold Display",
            Status = () => _c?.Status ?? "",
            On = () => _c?.On ?? false,
            Enabled = () => _c?.Enabled ?? false,
            Click = Toggle,
            Tip = () => _c?.Tip,
        });
        return m;
    }

    async void Toggle()
    {
        if (_c == null || _host == null) return;
        var t = _c.Toggle();
        _host.NotifyPanel();   // "Starting…" / "Turning off…" right away
        try { await t; }
        catch (Exception e) { Paths.Log("display: " + e.GetType().Name + " " + e.Message); }
        _c.Tick();
        _host.NotifyPanel();
    }

    public void OnExit() { _timer.Stop(); _timer.Dispose(); _c?.Dispose(); }
}
