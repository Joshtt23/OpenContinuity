// One feature = one class implementing IFeature, listed in Features.All. The tray hands every message after hello to
// the feature that claims its type, and adds each feature's menu items. Message types are "<feature>.<verb>";
// see docs/protocol/foldlink.md.
using System.Text.Json.Nodes;

namespace FoldLink;

interface IFeature
{
    /// Message types (phone -> PC) this feature handles.
    IReadOnlyCollection<string> Types { get; }
    /// Called once at start-up on the UI thread: keep the host, add menu items, start listeners.
    void Attach(FeatureHost host) { }
    /// Messages arrive on the UI thread.
    void OnMessage(JsonObject m) { }
    void OnBinary(byte[] data) { }
    void OnConnected(string phone) { }
    void OnDisconnected() { }
    /// Menu items shown under the status line (null = none).
    IEnumerable<ToolStripItem>? MenuItems() => null;
    /// [panel] What this feature adds to the left-click control panel (ControlPanel.cs); null = nothing. Called once.
    PanelModule? Panel() => null;
    /// Called once on the UI thread when FoldLink quits (before the process exits): release system resources.
    void OnExit() { }
}

/// What a feature can use.
sealed class FeatureHost
{
    public required LinkServer Link { get; init; }
    public required Control Ui { get; init; }          // Ui.BeginInvoke(...) to get onto the UI thread
    public required NotifyIcon Icon { get; init; }
    public Task<bool> Send(JsonObject m) => Link.Send(m);
    public Task<bool> SendBinary(byte[] data) => Link.SendBinary(data);
    public bool Connected => Link.PhoneName != null;
    /// [panel] Raised (UI thread) when a feature's state changed outside a phone message, so an open panel repaints.
    public event Action? PanelChanged;
    public void NotifyPanel() => PanelChanged?.Invoke();
}

static class Features
{
    // Add new features here (one line each).
    public static readonly IFeature[] All =
    {
        new DeckFeature(),
        new DeskFeature(),
        new MediaFeature(),
        new SendToFoldFeature(),
        new HandoffFeature(),
        new CameraFeature(),
        new CallFeature(),
        new SmsFeature(),
        new ActivityFeature(),
        new DisplayFeature(),
    };
}
