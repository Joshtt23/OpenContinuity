// "Phone in WacOS" item #1: incoming calls -> WacOS island (call.incoming/active/ended/result), Answer/Decline back
// (call.answer/decline, via the pipe). Without a WacOS client: a tray balloon for a ringing or missed call.
using System.Text.Json.Nodes;

namespace FoldLink;

sealed class CallFeature : IFeature
{
    public IReadOnlyCollection<string> Types { get; } = new[] { "call.incoming", "call.active", "call.ended", "call.result" };
    FeatureHost? _host;
    readonly HashSet<string> _shown = new();     // balloon once per call id and kind

    public void Attach(FeatureHost host) { _host = host; PhoneBridge.Attach(host); }

    public void OnMessage(JsonObject m)
    {
        PhoneBridge.Forward(m);
        Balloon(m);
    }

    /// No WacOS listening: a tray balloon for a ringing call or a missed call (display only, no actions).
    void Balloon(JsonObject m)
    {
        if (_host == null || (PhoneBridge.Hub?.ClientCount ?? 0) > 0) return;
        string t = m["t"]?.GetValue<string>() ?? "";
        string id = Str(m, "id") ?? "";
        string who = Str(m, "name") ?? Str(m, "number") ?? "Unknown caller";
        string? title = t switch
        {
            "call.incoming" => "Incoming call on " + (_host.Link.PhoneName ?? "the phone"),
            "call.ended" when m["missed"] is JsonValue v && v.TryGetValue(out bool missed) && missed => "Missed call",
            _ => null,
        };
        if (title == null || !_shown.Add(t + "|" + id)) return;
        if (_shown.Count > 100) _shown.Clear();
        _host.Icon.ShowBalloonTip(8000, title, who, ToolTipIcon.Info);
    }

    static string? Str(JsonObject m, string k) => m[k] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null;
}
