// Item #11 Universal remote: the pure part (no WinRT / COM / UI), exercised by `FoldLink.exe --selftest-media`.
// Message shapes: docs/protocol/foldlink.md ("media." rows).
using System.Text.Json.Nodes;

namespace FoldLink;

static class MediaModel
{
    public const int MaxText = 200;               // characters kept per text field from the phone
    public const int MaxArtChars = 96 * 1024;     // base64 characters accepted for art (160 px JPEG is ~10 KB)
    public static readonly string[] Actions = { "toggle", "play", "pause", "next", "prev" };

    /// What the PC reports in media.pc.state (art travels separately).
    public sealed record PcState(bool Active, string App, string Title, string Artist, string Album, bool Playing, int Vol, bool Muted);

    /// What the phone reports in media.fold.state, validated.
    public sealed record FoldState(bool Access, bool Active, string App, string Title, string Artist, string Album,
                                   bool Playing, long PositionMs, long DurationMs, int Vol, string Art);

    /// media.pc.state. art: null = leave out (unchanged on the phone), "" = none, else base64 JPEG.
    public static JsonObject PcStateJson(PcState s, string? art)
    {
        var j = new JsonObject
        {
            ["t"] = "media.pc.state", ["active"] = s.Active, ["app"] = s.App, ["title"] = s.Title, ["artist"] = s.Artist,
            ["album"] = s.Album, ["playing"] = s.Playing, ["vol"] = Math.Clamp(s.Vol, 0, 100), ["muted"] = s.Muted,
        };
        if (art != null) j["art"] = art;
        return j;
    }

    /// media.fold.state -> FoldState. A missing "art" keeps prev's art; invalid art is dropped.
    public static FoldState ParseFoldState(JsonObject m, FoldState? prev)
    {
        string art = m.ContainsKey("art") ? (Str(m, "art", int.MaxValue) is var a && a.Length <= MaxArtChars && IsBase64(a) ? a : "") : prev?.Art ?? "";
        return new FoldState(
            Bool(m, "access"), Bool(m, "active"), Str(m, "app"), Str(m, "title"), Str(m, "artist"), Str(m, "album"),
            Bool(m, "playing"), (long)Math.Max(0, Num(m, "position_ms") ?? 0), (long)Math.Max(0, Num(m, "duration_ms") ?? 0),
            (int)Math.Clamp(Math.Round(Num(m, "vol") ?? 0), 0, 100), art);
    }

    /// The action of media.pc.cmd / media.fold.cmd, or null if unknown.
    public static string? ParseAction(JsonObject m) => Str(m, "action", 16) is var a && Actions.Contains(a) ? a : null;

    public sealed record VolRequest(int? Level, int? Delta, bool? Mute);

    /// media.pc.vol{level 0-100 | delta | mute}; null if it has none of them.
    public static VolRequest? ParseVol(JsonObject m)
    {
        bool? mute = m["mute"] is JsonValue mv && mv.TryGetValue<bool>(out bool b) ? b : null;
        double? level = Num(m, "level"), delta = Num(m, "delta");
        if (level is double l) return new VolRequest((int)Math.Clamp(Math.Round(l), 0, 100), null, mute);
        if (delta is double d && Math.Round(d) != 0) return new VolRequest(null, (int)Math.Clamp(Math.Round(d), -100, 100), mute);
        return mute != null ? new VolRequest(null, null, mute) : null;
    }

    /// New 0-100 level for a request, or null if the level doesn't change.
    public static int? TargetLevel(int current, VolRequest r) =>
        r.Level ?? (r.Delta is int d ? Math.Clamp(current + d, 0, 100) : null);

    /// "Spotify.exe" -> "Spotify", "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic" -> "Media Player", "MSEdge" -> "Edge".
    public static string AppName(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return "";
        string s = aumid.Trim();
        int bang = s.IndexOf('!'); if (bang > 0) s = s[..bang];
        int us = s.LastIndexOf('_'); if (us > 0 && s.Length - us == 14) s = s[..us];   // package family publisher id
        s = Path.GetFileName(s.Replace('/', '\\'));
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        string key = s.ToLowerInvariant();
        foreach (var (k, v) in Known) if (key == k || key.EndsWith("." + k)) return v;
        int dot = s.LastIndexOf('.'); if (dot >= 0 && dot < s.Length - 1) s = s[(dot + 1)..];
        return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;
    }

    static readonly (string, string)[] Known =
    {
        ("msedge", "Edge"), ("chrome", "Chrome"), ("firefox", "Firefox"), ("spotify", "Spotify"), ("zunemusic", "Media Player"),
        ("zunevideo", "Movies & TV"), ("vlc", "VLC"), ("brave", "Brave"), ("opera", "Opera"), ("vivaldi", "Vivaldi"),
        ("applemusicwin", "Apple Music"), ("itunes", "iTunes"), ("tidal", "TIDAL"), ("discord", "Discord"),
    };

    /// The menu's now-playing line ("Title — Artist"), cut to fit, with & escaped for menus.
    public static string NowPlaying(string title, string artist, int max = 60)
    {
        string s = title.Length == 0 ? artist : artist.Length == 0 ? title : $"{title} — {artist}";
        if (s.Length > max) s = s[..(max - 1)] + "…";
        return s.Replace("&", "&&");
    }

    // ---- defensive JSON reading ----

    static string Str(JsonObject m, string k, int max = MaxText)
    {
        if (m[k] is not JsonValue v || !v.TryGetValue<string>(out var s) || s == null) return "";
        s = new string(s.Where(c => c >= ' ' || c == '\t').ToArray());
        return s.Length > max ? s[..max] + "…" : s;
    }

    static bool Bool(JsonObject m, string k) => m[k] is JsonValue v && v.TryGetValue<bool>(out bool b) && b;

    static double? Num(JsonObject m, string k) =>
        m[k] is JsonValue v && v.TryGetValue<double>(out double d) && double.IsFinite(d) ? d : null;

    static bool IsBase64(string s) =>
        s.Length % 4 == 0 && s.TrimEnd('=').Length >= s.Length - 2 &&
        s.TrimEnd('=').All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '+' or '/');
}
