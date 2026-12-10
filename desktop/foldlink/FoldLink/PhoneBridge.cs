// "Phone in WacOS": the pipe hub shared by CallFeature, SmsFeature and ActivityFeature. They pass the phone's call./sms./
// activity. messages to WacOS over the named pipe (PipeHub); WacOS's actions go back to the phone. Protocol:
// docs/protocol/foldlink.md.
using System.Text.Json.Nodes;

namespace FoldLink;

/// The shared pipe hub. Created by the first phone feature's Attach (UI thread); the pipe itself starts on the pool.
static class PhoneBridge
{
    public static PipeHub? Hub { get; private set; }

    public static void Attach(FeatureHost host)
    {
        if (Hub != null) return;
        var hub = new PipeHub(PipeHub.DefaultName, m => host.Send(m), Paths.Log);
        Hub = hub;
        // through the UI queue, like Tray's message events, so link changes stay in order with the phone's messages
        host.Link.Connected += name => host.Ui.BeginInvoke(() => hub.OnLink(name));
        Task.Run(() =>
        {
            try { hub.Start(); } catch (Exception e) { Paths.Log("pipe start failed: " + e); }
        });
    }

    public static void Forward(JsonObject m) => Hub?.FromPhone(m);
}
