// "Phone in WacOS" item #8: phone live activities -> WacOS island (activity.update/end), and the phone's reaction to
// the PC's own Live Updates (activity.pc.action). WacOS's timer/progress go back via the pipe (activity.pc.update/end).
using System.Text.Json.Nodes;

namespace FoldLink;

sealed class ActivityFeature : IFeature
{
    public IReadOnlyCollection<string> Types { get; } = new[] { "activity.update", "activity.end", "activity.pc.action" };
    public void Attach(FeatureHost host) => PhoneBridge.Attach(host);
    public void OnMessage(JsonObject m) => PhoneBridge.Forward(m);
}
