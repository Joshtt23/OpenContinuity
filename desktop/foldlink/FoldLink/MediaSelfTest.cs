// `FoldLink.exe --selftest-media`: headless and read-only. Checks the media.* JSON mapping, then prints the PC's
// current GSMTC session and master volume. It never changes volume or playback, takes no mutex and opens no port,
// so it can run while FoldLink itself is running. Exit code 0 = all checks passed.
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace FoldLink;

static class MediaSelfTest
{
    static int _fail;

    public static int Run()
    {
        if (GetStdHandle(-11) is 0 or -1) AttachConsole(-1);    // launched from a console without redirection
        Console.WriteLine("FoldLink media self-test (read-only)");
        Mapping();
        Console.WriteLine(_fail == 0 ? "mapping: all checks passed" : $"mapping: {_fail} check(s) FAILED");

        try
        {
            var pc = new PcMedia();
            pc.InitAsync().GetAwaiter().GetResult();
            var i = pc.ReadAsync().GetAwaiter().GetResult();
            Console.WriteLine(i.Active
                ? $"GSMTC session: app=\"{i.App}\" title=\"{i.Title}\" artist=\"{i.Artist}\" album=\"{i.Album}\" playing={i.Playing} art={i.Art.Length} base64 chars"
                : "GSMTC session: none");
            var v = SystemVolume.Read();
            Console.WriteLine(v is { } x ? $"volume: {x.level}%{(x.muted ? " (muted)" : "")}" : "volume: no default playback device");
            var s = new MediaModel.PcState(i.Active, i.App, i.Title, i.Artist, i.Album, i.Playing, v?.level ?? 0, v?.muted ?? false);
            Console.WriteLine("media.pc.state (art left out): " + MediaModel.PcStateJson(s, null).ToJsonString());
        }
        catch (Exception e) { Console.WriteLine("system read failed: " + e.Message); _fail++; }
        Console.Out.Flush();
        return _fail == 0 ? 0 : 1;
    }

    static void Mapping()
    {
        JsonObject J(string s) => (JsonObject)JsonNode.Parse(s)!;

        var st = MediaModel.ParseFoldState(J("""{"t":"media.fold.state","access":true,"active":true,"app":"Spotify","title":"Song","artist":"A\u0007B","album":"Al","playing":true,"position_ms":1234,"duration_ms":200000,"vol":140,"art":"QUJD"}"""), null);
        Eq(st.Access && st.Active && st.Playing, true, "fold state flags");
        Eq(st.Vol, 100, "fold vol clamped");
        Eq(st.Artist, "AB", "control chars dropped");
        Eq(st.PositionMs, 1234L, "position");
        Eq(st.Art, "QUJD", "art kept");
        Eq(MediaModel.ParseFoldState(J("""{"active":true,"title":"x"}"""), st).Art, "QUJD", "missing art = unchanged");
        Eq(MediaModel.ParseFoldState(J("""{"art":"<script>"}"""), st).Art, "", "bad art dropped");
        Eq(MediaModel.ParseFoldState(J("""{"title":5,"vol":"x","playing":"yes"}"""), null) is { Title: "", Vol: 0, Playing: false }, true, "wrong types tolerated");
        Eq(MediaModel.ParseFoldState(J("{\"title\":\"" + new string('x', 500) + "\"}"), null).Title.Length, MediaModel.MaxText + 1, "long title cut");

        Eq(MediaModel.ParseAction(J("""{"action":"next"}""")), "next", "action next");
        Eq(MediaModel.ParseAction(J("""{"action":"format c:"}""")), null, "unknown action");
        Eq(MediaModel.ParseAction(J("""{"action":3}""")), null, "non-string action");

        Eq(MediaModel.ParseVol(J("""{"level":55.6}""")), new MediaModel.VolRequest(56, null, null), "vol level");
        Eq(MediaModel.ParseVol(J("""{"level":-4}"""))?.Level, 0, "vol level clamped");
        Eq(MediaModel.ParseVol(J("""{"delta":-5}""")), new MediaModel.VolRequest(null, -5, null), "vol delta");
        Eq(MediaModel.ParseVol(J("""{"mute":true}""")), new MediaModel.VolRequest(null, null, true), "mute");
        Eq(MediaModel.ParseVol(J("""{"delta":0}""")), null, "zero delta");
        Eq(MediaModel.ParseVol(J("""{}""")), null, "empty vol");
        Eq(MediaModel.TargetLevel(98, new(null, 5, null)), 100, "delta clamps");
        Eq(MediaModel.TargetLevel(40, new(null, null, true)), null, "mute only: level unchanged");

        var j = MediaModel.PcStateJson(new MediaModel.PcState(true, "Spotify", "T", "A", "Al", true, 120, false), null);
        Eq(j["t"]!.GetValue<string>(), "media.pc.state", "pc state type");
        Eq(j["vol"]!.GetValue<int>(), 100, "pc vol clamped");
        Eq(j.ContainsKey("art"), false, "art left out");
        Eq(MediaModel.PcStateJson(new MediaModel.PcState(false, "", "", "", "", false, 0, true), "")["art"]!.GetValue<string>(), "", "no art = empty");

        Eq(MediaModel.AppName("Spotify.exe"), "Spotify", "app spotify");
        Eq(MediaModel.AppName("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic"), "Media Player", "app zune");
        Eq(MediaModel.AppName("MSEdge"), "Edge", "app edge");
        Eq(MediaModel.AppName("308046B0AF4A39CB"), "308046B0AF4A39CB", "app opaque id");
        Eq(MediaModel.AppName(@"C:\Program Files\VideoLAN\VLC\vlc.exe"), "VLC", "app path");
        Eq(MediaModel.AppName(null), "", "app none");
        Eq(MediaModel.NowPlaying("Rock & Roll", "Band"), "Rock && Roll — Band", "menu text escaped");
        Eq(MediaModel.NowPlaying("", "Band"), "Band", "artist only");
    }

    static void Eq<T>(T actual, T expected, string what)
    {
        if (EqualityComparer<T>.Default.Equals(actual, expected)) return;
        _fail++;
        Console.WriteLine($"FAIL {what}: got {actual}, want {expected}");
    }

    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] static extern nint GetStdHandle(int n);
}
