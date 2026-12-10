// "Phone in WacOS" item #2: texts -> WacOS notification card (sms.message/cleared/result); reply / mark-as-read back
// (sms.reply/read, via the pipe). The phone replies only through the messaging app's own notification action.
using System.Text.Json.Nodes;

namespace FoldLink;

sealed class SmsFeature : IFeature
{
    public IReadOnlyCollection<string> Types { get; } = new[] { "sms.message", "sms.cleared", "sms.result" };
    public void Attach(FeatureHost host) => PhoneBridge.Attach(host);
    public void OnMessage(JsonObject m) => PhoneBridge.Forward(m);
}
