// Control Deck messages (phone -> PC): field validation as pure functions. Each returns null when the message is valid
// (and fills the outs), else the text for deck.error. Numbers are clamped, unknown enum values are errors.
using System.Text.Json.Nodes;

namespace FoldLink;

static class DeckProtocol
{
    public const int MaxText = 4000, MaxMove = 4000, MaxWheel = 2400;

    public static readonly string[] Types =
        { "deck.open", "deck.close", "deck.media", "deck.volume", "deck.wacos", "deck.run", "deck.url", "deck.keys",
          "deck.mouse", "deck.click", "deck.scroll", "deck.text", "deck.key" };
    /// Mouse and keyboard control: refused while allowInput is off.
    public static readonly string[] InputTypes = { "deck.mouse", "deck.click", "deck.scroll", "deck.text", "deck.key", "deck.keys" };
    public static readonly string[] MediaActions = { "toggle", "play", "pause", "next", "prev" };
    public static readonly string[] WacOSActions =
        { "launchpad", "mission", "spotlight", "stage", "desktop", "shot.full", "shot.region", "shot.toolbar", "control", "notifications" };

    public static string? Str(JsonObject m, string k) => m[k] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    public static double? Num(JsonObject m, string k) => m[k] is JsonValue v && v.TryGetValue(out double d) && double.IsFinite(d) ? d : null;
    public static bool? Bool(JsonObject m, string k) => m[k] is JsonValue v && v.TryGetValue(out bool b) ? b : null;
    static bool Has(JsonObject m, string k) => m[k] != null;

    public static string? Media(JsonObject m, out string action)
    {
        action = Str(m, "action") ?? "";
        return MediaActions.Contains(action) ? null : "action must be toggle, play, pause, next or prev";
    }

    public static string? Volume(JsonObject m, out int? level, out bool? mute, out int? step)
    {
        level = null; mute = null; step = null;
        if (Has(m, "level")) { if (Num(m, "level") is not double l) return "level must be a number"; level = (int)Math.Round(Math.Clamp(l, 0, 100)); }
        if (Has(m, "mute")) { if (Bool(m, "mute") is not bool b) return "mute must be true or false"; mute = b; }
        if (Has(m, "step")) { if (Num(m, "step") is not double s) return "step must be a number"; step = (int)Math.Round(Math.Clamp(s, -100, 100)); }
        return level == null && mute == null && step == null ? "level, mute or step is required" : null;
    }

    public static string? WacOS(JsonObject m, out string action, out bool clip, out int? display)
    {
        action = Str(m, "action") ?? ""; clip = false; display = null;
        if (!WacOSActions.Contains(action)) return "unknown WacOS action";
        if (Has(m, "clip")) { if (Bool(m, "clip") is not bool c) return "clip must be true or false"; clip = c; }
        if (Has(m, "display"))
        {
            if (Num(m, "display") is not double d || d < 0 || d > 63 || d != Math.Floor(d)) return "display must be a monitor index";
            display = (int)d;
        }
        return null;
    }

    public static string? Run(JsonObject m, out string id)
    {
        id = Str(m, "id") ?? "";
        return DeckCatalogue.ValidId(id) ? null : "invalid id";
    }

    /// deck.url: http and https only (ms-settings and everything else only through the PC catalogue).
    public static string? Url(JsonObject m, out Uri? uri) =>
        DeckCatalogue.IsAllowedUrl(Str(m, "url"), false, out uri) ? null : "only http and https links can be opened";

    public static string? Keys(JsonObject m, out ushort[] keys) =>
        DeckInput.TryParseCombo(Str(m, "combo"), out keys) ? null : "unknown key combination";

    public static string? Key(JsonObject m, out ushort[] keys)
    {
        keys = Array.Empty<ushort>();
        string key = Str(m, "key") ?? "";
        if (!DeckInput.SpecialKeys.Contains(key)) return "unknown key";
        var list = new List<ushort>();
        if (Has(m, "mods"))
        {
            if (m["mods"] is not JsonArray a || a.Count > 4) return "mods must be a list of ctrl, alt, shift, win";
            foreach (var n in a)
            {
                string? s = n is JsonValue v && v.TryGetValue(out string? x) ? x : null;
                if (s == null || !DeckInput.ModifierNames.Contains(s)) return "mods must be a list of ctrl, alt, shift, win";
                ushort vk = DeckInput.ModifierCode(s);
                if (!list.Contains(vk)) list.Add(vk);
            }
        }
        list.Add(DeckInput.KeyCode(key));
        keys = list.ToArray();
        return null;
    }

    public static string? Mouse(JsonObject m, out double dx, out double dy)
    {
        dx = dy = 0;
        if (Num(m, "dx") is not double x || Num(m, "dy") is not double y) return "dx and dy must be numbers";
        dx = Math.Clamp(x, -MaxMove, MaxMove); dy = Math.Clamp(y, -MaxMove, MaxMove);
        return null;
    }

    public static string? Click(JsonObject m, out string button, out string action, out int count)
    {
        button = Str(m, "button") ?? "left"; action = Str(m, "action") ?? "click"; count = 1;
        if (button is not ("left" or "right" or "middle")) return "button must be left, right or middle";
        if (action is not ("click" or "down" or "up")) return "action must be click, down or up";
        if (Has(m, "count"))
        {
            double? c = Num(m, "count");
            if (c is not (1.0 or 2.0)) return "count must be 1 or 2";
            count = (int)c.Value;
        }
        return null;
    }

    public static string? Scroll(JsonObject m, out double dx, out double dy)
    {
        dx = dy = 0;
        if (Has(m, "dx")) { if (Num(m, "dx") is not double x) return "dx must be a number"; dx = Math.Clamp(x, -MaxWheel, MaxWheel); }
        if (Has(m, "dy")) { if (Num(m, "dy") is not double y) return "dy must be a number"; dy = Math.Clamp(y, -MaxWheel, MaxWheel); }
        return Has(m, "dx") || Has(m, "dy") ? null : "dx or dy is required";
    }

    public static string? Text(JsonObject m, out string s)
    {
        s = "";
        if (Str(m, "s") is not string t) return "s must be text";
        s = t;
        return s.Length > MaxText ? $"text longer than {MaxText} characters" : null;
    }
}
