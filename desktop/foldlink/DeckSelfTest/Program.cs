// Control Deck self-test: checks the pure logic compiled from ../FoldLink (combo parsing, multi-monitor pointer math,
// catalogue and message validation, text -> INPUT). It never calls SendInput or posts any window message.
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using FoldLink;

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) pass++; else { fail++; Console.WriteLine($"FAIL {name} {detail}"); }
}
void Eq<T>(string name, T actual, T expected) => Check(name, EqualityComparer<T>.Default.Equals(actual, expected), $"got {actual}, want {expected}");
string Hex(ushort[] k) => string.Join(",", k.Select(v => v.ToString("X2")));
JsonObject J(string s) => (JsonObject)JsonNode.Parse(s)!;

// ---------------------------------------------------------------- INPUT layout
Eq("INPUT size", Marshal.SizeOf<INPUT>(), IntPtr.Size == 8 ? 40 : 28);

// ---------------------------------------------------------------- key combos
{
    Check("ctrl+shift+t", DeckInput.TryParseCombo("ctrl+shift+t", out var k) && Hex(k) == "11,10,54", Hex(k));
    Check("win+d", DeckInput.TryParseCombo("win+d", out k) && Hex(k) == "5B,44", Hex(k));
    Check("alt+f4", DeckInput.TryParseCombo("alt+f4", out k) && Hex(k) == "12,73", Hex(k));
    Check("Shift + Ctrl + Esc (order, case, spaces)", DeckInput.TryParseCombo(" Shift + Ctrl + Esc ", out k) && Hex(k) == "11,10,1B", Hex(k));
    Check("cmd+space", DeckInput.TryParseCombo("cmd+space", out k) && Hex(k) == "5B,20", Hex(k));
    Check("win alone", DeckInput.TryParseCombo("win", out k) && Hex(k) == "5B", Hex(k));
    Check("ctrl+plus", DeckInput.TryParseCombo("ctrl+plus", out k) && Hex(k) == "11,BB", Hex(k));
    foreach (var bad in new[] { "", "   ", "ctrl+", "ctrl++", "ctrl+foo", "a+b", "ctrl+shift+t+x", "hyper+a", new string('a', 65), "ctrl+f25" })
        Check($"invalid combo '{bad}'", !DeckInput.TryParseCombo(bad, out _));
    Check("null combo", !DeckInput.TryParseCombo(null, out _));

    DeckInput.TryParseCombo("ctrl+shift+t", out k);
    var chord = DeckInput.Chord(k);
    Check("chord: 3 down then 3 up in reverse",
        chord.Length == 6 && chord.Select(i => i.u.ki.wVk).SequenceEqual(new ushort[] { 0x11, 0x10, 0x54, 0x54, 0x10, 0x11 })
        && chord.Take(3).All(i => (i.u.ki.dwFlags & DeckInput.KEYEVENTF_KEYUP) == 0) && chord.Skip(3).All(i => (i.u.ki.dwFlags & DeckInput.KEYEVENTF_KEYUP) != 0)
        && chord.All(i => i.type == DeckInput.INPUT_KEYBOARD));
    DeckInput.TryParseCombo("win+left", out k);
    chord = DeckInput.Chord(k);
    Check("win and arrows are extended keys", chord.All(i => (i.u.ki.dwFlags & DeckInput.KEYEVENTF_EXTENDEDKEY) != 0));
    DeckInput.TryParseCombo("ctrl+c", out k);
    Check("ctrl and letters are not extended", DeckInput.Chord(k).All(i => (i.u.ki.dwFlags & DeckInput.KEYEVENTF_EXTENDEDKEY) == 0));
}

// ---------------------------------------------------------------- multi-monitor pointer (owner's layout)
{
    var d2 = new Rect(0, 0, 3440, 1440);              // primary 3440x1440
    var d1 = new Rect(714, -1080, 714 + 1920, 0);     // 1920x1080 above
    var d3 = new Rect(-1440, -1111, 0, -1111 + 2560); // portrait, left
    var d4 = new Rect(3440, -1109, 3440 + 1440, -1109 + 2560); // portrait, right
    var mons = new[] { d2, d1, d3, d4 };
    (int, int) M(int x, int y, int dx, int dy) => DeckInput.MoveTarget(x, y, dx, dy, mons);

    Eq("D2 -> D1 up (above D1's span)", M(1000, 10, 0, -30), (1000, -20));
    Eq("D1 -> D2 down", M(1000, -5, 0, 10), (1000, 5));
    Eq("D2 up where nothing is above: stays on D2's top edge", M(100, 10, 0, -30), (100, 0));
    Eq("D1 left into the gap above D2: stays on D1", M(720, -500, -30, 0), (714, -500));
    Eq("D1 right into the gap between D1 and D4: stays on D1", M(2630, -500, 100, 0), (2633, -500));
    Eq("D2 -> D3 left", M(5, 500, -20, 0), (-15, 500));
    Eq("off the left of D3: clamped", M(-1400, 0, -100, 0), (-1440, 0));
    Eq("off the top of D3: clamped", M(-500, -1100, 0, -50), (-500, -1111));
    Eq("D2 -> D4 right", M(3430, 800, 20, 0), (3450, 800));
    Eq("D2 top-right corner diagonally into D4", M(3439, 0, 20, -20), (3459, -20));
    Eq("off the bottom of D2", M(1000, 1430, 0, 50), (1000, 1439));
    Eq("below D2 near D3's bottom: onto D3", M(-100, 1440, 0, 20), (-100, 1448));
    Eq("off the right of D4", M(4870, 0, 100, 0), (4879, 0));
    Eq("huge jump far away lands on the nearest monitor's edge", M(0, 0, -4000, -4000), (-1440, -1111));
    foreach (var (x, y) in new[] { (100, -20), (690, -500), (2700, -500), (-15, 1460), (3500, 1460), (4000, -1110) })
    {
        var (tx, ty) = M(x, y, 0, 0);
        Check($"({x},{y}) ends on a monitor", mons.Any(r => r.Contains(tx, ty)), $"({tx},{ty})");
    }
    Eq("no monitors: plain add", DeckInput.MoveTarget(5, 5, 3, -2, Array.Empty<Rect>()), (8, 3));

    // MOUSEEVENTF_VIRTUALDESK normalisation over the owner's virtual screen (-1440,-1111)-(4880,1451)
    var virt = new Rect(-1440, -1111, 4880, 1451);
    Eq("virtual top-left -> 0,0", DeckInput.Normalise(-1440, -1111, virt), (0, 0));
    Eq("virtual bottom-right -> 65535,65535", DeckInput.Normalise(4879, 1450, virt), (65535, 65535));
    Eq("outside clamps", DeckInput.Normalise(-5000, 9000, virt), (0, 65535));
    int vw = virt.Right - virt.Left, vh = virt.Bottom - virt.Top;
    bool exact = true;
    for (int x = virt.Left; x < virt.Right; x++)
    {
        var (nx, _) = DeckInput.Normalise(x, 0, virt);
        if (virt.Left + (int)Math.Round(nx * (double)(vw - 1) / 65535) != x) { exact = false; break; }
    }
    for (int y = virt.Top; y < virt.Bottom; y++)
    {
        var (_, ny) = DeckInput.Normalise(0, y, virt);
        if (virt.Top + (int)Math.Round(ny * (double)(vh - 1) / 65535) != y) { exact = false; break; }
    }
    Check("every pixel round-trips through 0..65535", exact);
    var mv = DeckInput.Move(123, 456);
    Check("move input flags", mv.type == DeckInput.INPUT_MOUSE && mv.u.mi.dx == 123 && mv.u.mi.dy == 456
        && mv.u.mi.dwFlags == (DeckInput.MOUSEEVENTF_MOVE | DeckInput.MOUSEEVENTF_ABSOLUTE | DeckInput.MOUSEEVENTF_VIRTUALDESK));

    var order = DeckInput.Order(new[]
    {
        new DeckMonitor("DISPLAY4", d4, false), new DeckMonitor("DISPLAY1", d1, false),
        new DeckMonitor("DISPLAY3", d3, false), new DeckMonitor("DISPLAY2", d2, true),
    });
    Eq("monitor order: primary first, then left to right", string.Join(",", order.Select(o => o.Name)), "DISPLAY2,DISPLAY3,DISPLAY1,DISPLAY4");

    var acc = new Accumulator();
    Eq("accumulator keeps fractions", string.Join(",", new[] { 0.5, 0.25, 0.5, -0.75, -0.75, -0.5 }.Select(acc.Take)), "0,0,1,0,-1,0");
}

// ---------------------------------------------------------------- clicks and wheel
{
    var c = DeckInput.Click("left", "click", 2);
    Check("double click = down,up,down,up", c.Select(i => i.u.mi.dwFlags).SequenceEqual(new uint[] { 2, 4, 2, 4 }));
    Check("right down only", DeckInput.Click("right", "down", 1).Single().u.mi.dwFlags == DeckInput.MOUSEEVENTF_RIGHTDOWN);
    Check("middle up only", DeckInput.Click("middle", "up", 1).Single().u.mi.dwFlags == DeckInput.MOUSEEVENTF_MIDDLEUP);
    var w = DeckInput.Wheel(-120, 240);
    Check("wheel: vertical then horizontal, signed", w.Length == 2 && w[0].u.mi.dwFlags == DeckInput.MOUSEEVENTF_WHEEL && (int)w[0].u.mi.mouseData == 240
        && w[1].u.mi.dwFlags == DeckInput.MOUSEEVENTF_HWHEEL && (int)w[1].u.mi.mouseData == -120);
    Eq("no wheel for zero", DeckInput.Wheel(0, 0).Length, 0);

    var held = new HeldButtons();
    held.Track("left", "down"); held.Track("right", "down"); held.Track("right", "up"); held.Track("middle", "click"); held.Track("left", "down");
    var ups = held.Release();
    Check("held buttons: only left released on close", ups.Length == 1 && ups[0].u.mi.dwFlags == DeckInput.MOUSEEVENTF_LEFTUP && held.Count == 0);
    Eq("nothing held, nothing sent", held.Release().Length, 0);
}

// ---------------------------------------------------------------- text -> INPUT
{
    string Desc(INPUT[] a) => string.Join(" ", a.Select(i => (i.u.ki.dwFlags & DeckInput.KEYEVENTF_UNICODE) != 0
        ? $"u{i.u.ki.wScan:X4}{((i.u.ki.dwFlags & DeckInput.KEYEVENTF_KEYUP) != 0 ? "^" : "v")}"
        : $"k{i.u.ki.wVk:X2}{((i.u.ki.dwFlags & DeckInput.KEYEVENTF_KEYUP) != 0 ? "^" : "v")}"));
    Eq("a newline b", Desc(DeckInput.Text("a\nb")), "u0061v u0061^ k0Dv k0D^ u0062v u0062^");
    Eq("CRLF is one Enter, lone CR is Enter", Desc(DeckInput.Text("\r\nx\r")), "k0Dv k0D^ u0078v u0078^ k0Dv k0D^");
    Eq("emoji surrogate pair in order", Desc(DeckInput.Text("\U0001F600")), "uD83Dv uD83D^ uDE00v uDE00^");
    Eq("tab, control chars dropped", Desc(DeckInput.Text("\t\u0007\u007F\u0001é")), "k09v k09^ u00E9v u00E9^");
    Check("unicode inputs carry no virtual key", DeckInput.Text("Zx").All(i => i.u.ki.wVk == 0 && i.type == DeckInput.INPUT_KEYBOARD));
    Eq("4000 chars -> 8000 inputs", DeckInput.Text(new string('x', 4000)).Length, 8000);
}

// ---------------------------------------------------------------- catalogue (deck.json)
{
    var def = DeckCatalogue.Parse(DeckCatalogue.DefaultText);
    Check("default parses with no problems", def.Problems.Count == 0, string.Join("; ", def.Problems));
    Eq("default items", string.Join(",", def.Items.Select(i => i.Id)), "explorer,downloads,github,taskmgr");
    Check("default allows input", def.AllowInput);

    var c = DeckCatalogue.Parse("""
    {
      // comments and trailing commas are fine
      "allowInput": false,
      "items": [
        {"id": "ok", "name": "OK", "kind": "app", "target": "notepad.exe", "args": "x.txt", "icon": "doc.text"},
        {"id": "Bad ID", "name": "x", "kind": "app", "target": "a"},
        {"id": "a/b", "name": "x", "kind": "app", "target": "a"},
        {"id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "name": "x", "kind": "app", "target": "a"},
        {"id": "js", "name": "x", "kind": "url", "target": "javascript:alert(1)"},
        {"id": "file", "name": "x", "kind": "url", "target": "file:///C:/Windows/System32/calc.exe"},
        {"id": "ftp", "name": "x", "kind": "url", "target": "ftp://example.com"},
        {"id": "settings", "name": "Display", "kind": "url", "target": "ms-settings:display"},
        {"id": "web", "name": "Web", "kind": "url", "target": "https://example.com/a?b=c"},
        {"id": "nokind", "name": "x", "target": "a"},
        {"id": "badkind", "name": "x", "kind": "shell", "target": "a"},
        {"id": "notarget", "name": "x", "kind": "app"},
        {"id": "noname", "kind": "app", "target": "a"},
        {"id": "badkeys", "name": "x", "kind": "keys", "target": "ctrl+nope"},
        {"id": "badwin", "name": "x", "kind": "command", "target": "a", "window": "fullscreen"},
        {"id": "cmd", "name": "Cmd", "kind": "command", "target": "a.exe", "window": "hidden"},
        {"id": "badicon", "name": "x", "kind": "app", "target": "a", "icon": "<svg>"},
        {"id": "ok", "name": "Dup", "kind": "app", "target": "b"},
        "not an object",
        {"id": "numid", "name": 5, "kind": "app", "target": "a"},
      ],
    }
    """);
    Eq("valid items kept", string.Join(",", c.Items.Select(i => i.Id)), "ok,settings,web,cmd");
    Eq("every bad item reported", c.Problems.Count, 16);
    Check("allowInput false read", !c.AllowInput);
    Check("args kept for app", c.Find("ok")?.Args == "x.txt" && c.Find("ok")?.Icon == "doc.text");
    Check("window kept for command", c.Find("cmd")?.Window == "hidden");

    var broken = DeckCatalogue.Parse("{ \"allowInput\": false, \"items\": [ {\"id\": } ] }");
    Check("broken JSON: no items, problem logged", broken.Items.Count == 0 && broken.Problems.Count == 1);
    Check("broken JSON keeps allowInput false", !broken.AllowInput);
    Check("broken JSON without allowInput defaults to allowed", DeckCatalogue.Parse("{ nope").AllowInput);
    Check("top level array refused", DeckCatalogue.Parse("[]").Problems.Count == 1);
    Check("allowInput not a bool", DeckCatalogue.Parse("{\"allowInput\": \"no\"}").Problems.Count == 1);

    string off = DeckCatalogue.SetAllowInput(DeckCatalogue.DefaultText, false);
    Check("SetAllowInput keeps comments", off.StartsWith("// Control Deck shortcuts") && off.Contains("allowInput = false stops"));
    Check("SetAllowInput off", !DeckCatalogue.Parse(off).AllowInput && DeckCatalogue.Parse(off).Items.Count == 4);
    Check("SetAllowInput back on", DeckCatalogue.Parse(DeckCatalogue.SetAllowInput(off, true)).AllowInput);
    string ins = DeckCatalogue.SetAllowInput("{\n  \"items\": []\n}", false);
    Check("SetAllowInput inserts when missing", !DeckCatalogue.Parse(ins).AllowInput && DeckCatalogue.Parse(ins).Problems.Count == 0, ins);

    // only the top-level property is ever rewritten: not a mention in a comment, a string, or a nested object
    string tricky = """
    // "allowInput": true  (a comment that looks like the property)
    /* "allowInput": true */
    {
      "items": [
        {"id": "x", "name": "X \"allowInput\": true", "kind": "command", "target": "a.exe", "args": "--set \"allowInput\": true",
         "nested": {"allowInput": true}}
      ],
      "allowInput": true
    }
    """;
    string trickyOff = DeckCatalogue.SetAllowInput(tricky, false);
    int last = tricky.LastIndexOf("true", StringComparison.Ordinal);
    Check("tricky: top-level value flipped", !DeckCatalogue.Parse(trickyOff).AllowInput);
    Check("tricky: only the top-level literal changed", trickyOff == tricky[..last] + "false" + tricky[(last + 4)..], trickyOff);
    Check("tricky: args untouched", DeckCatalogue.Parse(trickyOff).Find("x")?.Args == "--set \"allowInput\": true");
    string commentOnly = """
    // "allowInput": true { here
    {
      "items": [ {"id":"a","name":"A","kind":"app","target":"b","args":"\"allowInput\": true"} ]
    }
    """;
    string inserted = DeckCatalogue.SetAllowInput(commentOnly, false);
    Check("only mentioned in comment/args: inserted at the root, comment kept",
        inserted.StartsWith("// \"allowInput\": true { here") && inserted.Contains("{" + Environment.NewLine + "  \"allowInput\": false,")
        && !DeckCatalogue.Parse(inserted).AllowInput && DeckCatalogue.Parse(inserted).Items.Count == 1, inserted);
    Check("broken JSON: commented false is not read as the setting", DeckCatalogue.Parse("// \"allowInput\": false\n{ \"items\": [ ").AllowInput);

    Check("ids", DeckCatalogue.ValidId("a.b_c-9") && !DeckCatalogue.ValidId("") && !DeckCatalogue.ValidId("A") && !DeckCatalogue.ValidId("../x") && !DeckCatalogue.ValidId(null));
}

// ---------------------------------------------------------------- deck.url scheme rules
{
    string? U(string json) => DeckProtocol.Url(J(json), out _);
    Check("https ok", U("""{"url":"https://github.com/x?y=1"}""") == null);
    Check("http ok", U("""{"url":"http://192.168.1.10:8080/"}""") == null);
    foreach (var bad in new[] { "ms-settings:display", "file:///C:/Windows/notepad.exe", "javascript:alert(1)", "C:\\Windows\\System32\\cmd.exe",
                                "\\\\server\\share\\x.exe", "mailto:a@b.c", "shell:startup", "search-ms:query=x", "https://", "relative/path",
                                "https://a.com/\nx", "https://a.com/" + new string('x', 2100) })
        Check($"deck.url refuses {bad[..Math.Min(bad.Length, 40)].Replace("\n", "\\n")}", U(new JsonObject { ["url"] = bad }.ToJsonString()) != null);
    Check("deck.url not a string", U("""{"url":5}""") != null && U("{}") != null);
}

// ---------------------------------------------------------------- message validation
{
    Check("mouse ok", DeckProtocol.Mouse(J("""{"dx":1.5,"dy":-2}"""), out var dx, out var dy) == null && dx == 1.5 && dy == -2);
    Check("mouse clamped", DeckProtocol.Mouse(J("""{"dx":100000,"dy":-1e9}"""), out dx, out dy) == null && dx == 4000 && dy == -4000);
    Check("mouse string refused", DeckProtocol.Mouse(J("""{"dx":"1","dy":2}"""), out _, out _) != null);
    Check("mouse missing refused", DeckProtocol.Mouse(J("""{"dx":1}"""), out _, out _) != null);

    Check("click default", DeckProtocol.Click(J("{}"), out var b, out var a, out var n) == null && b == "left" && a == "click" && n == 1);
    Check("click double right", DeckProtocol.Click(J("""{"button":"right","count":2}"""), out b, out _, out n) == null && b == "right" && n == 2);
    Check("click bad button", DeckProtocol.Click(J("""{"button":"x1"}"""), out _, out _, out _) != null);
    Check("click bad action", DeckProtocol.Click(J("""{"action":"hold"}"""), out _, out _, out _) != null);
    Check("click count 3 refused", DeckProtocol.Click(J("""{"count":3}"""), out _, out _, out _) != null);

    Check("scroll ok", DeckProtocol.Scroll(J("""{"dy":-60.5}"""), out var sx, out var sy) == null && sx == 0 && sy == -60.5);
    Check("scroll clamped", DeckProtocol.Scroll(J("""{"dx":99999}"""), out sx, out _) == null && sx == 2400);
    Check("scroll empty refused", DeckProtocol.Scroll(J("{}"), out _, out _) != null);

    Check("text ok", DeckProtocol.Text(J("""{"s":"hello"}"""), out var s) == null && s == "hello");
    Check("text 4000 ok", DeckProtocol.Text(new JsonObject { ["s"] = new string('a', 4000) }, out _) == null);
    Check("text 4001 refused", DeckProtocol.Text(J(new JsonObject { ["s"] = new string('a', 4001) }.ToJsonString()), out _) != null);
    Check("text not string refused", DeckProtocol.Text(J("""{"s":["a"]}"""), out _) != null);

    Check("key with mods", DeckProtocol.Key(J("""{"key":"left","mods":["shift","ctrl","shift"]}"""), out var k) == null && Hex(k) == "10,11,25", Hex(k));
    Check("key f12", DeckProtocol.Key(J("""{"key":"f12"}"""), out k) == null && Hex(k) == "7B");
    Check("key f13 refused", DeckProtocol.Key(J("""{"key":"f13"}"""), out _) != null);
    Check("key letter refused (use text)", DeckProtocol.Key(J("""{"key":"a"}"""), out _) != null);
    Check("key bad mod refused", DeckProtocol.Key(J("""{"key":"tab","mods":["hyper"]}"""), out _) != null);
    Check("key mods not list refused", DeckProtocol.Key(J("""{"key":"tab","mods":"ctrl"}"""), out _) != null);
    Check("keys combo", DeckProtocol.Keys(J("""{"combo":"alt+f4"}"""), out k) == null && Hex(k) == "12,73");
    Check("keys bad combo", DeckProtocol.Keys(J("""{"combo":"alt+f4; rm -rf"}"""), out _) != null);

    Check("media ok", DeckProtocol.Media(J("""{"action":"next"}"""), out var ma) == null && ma == "next");
    Check("media stop refused", DeckProtocol.Media(J("""{"action":"stop"}"""), out _) != null);

    Check("volume level clamped", DeckProtocol.Volume(J("""{"level":150}"""), out var lv, out var mu, out var st) == null && lv == 100 && mu == null && st == null);
    Check("volume mute + step", DeckProtocol.Volume(J("""{"mute":true,"step":-5}"""), out lv, out mu, out st) == null && lv == null && mu == true && st == -5);
    Check("volume empty refused", DeckProtocol.Volume(J("{}"), out _, out _, out _) != null);
    Check("volume mute not bool", DeckProtocol.Volume(J("""{"mute":"yes"}"""), out _, out _, out _) != null);

    Check("wacos ok", DeckProtocol.WacOS(J("""{"action":"shot.region","clip":true,"display":2}"""), out var wa, out var clip, out var disp) == null
        && wa == "shot.region" && clip && disp == 2);
    Check("wacos unknown action", DeckProtocol.WacOS(J("""{"action":"rm"}"""), out _, out _, out _) != null);
    Check("wacos display -1", DeckProtocol.WacOS(J("""{"action":"spotlight","display":-1}"""), out _, out _, out _) != null);
    Check("wacos display 1.5", DeckProtocol.WacOS(J("""{"action":"spotlight","display":1.5}"""), out _, out _, out _) != null);
    foreach (var act in DeckProtocol.WacOSActions)
        Check("wacos " + act, DeckProtocol.WacOS(new JsonObject { ["action"] = act }, out _, out _, out _) == null);

    Check("run ok", DeckProtocol.Run(J("""{"id":"github"}"""), out var id) == null && id == "github");
    Check("run path refused", DeckProtocol.Run(J("""{"id":"..\\x"}"""), out _) != null);
    Check("run missing refused", DeckProtocol.Run(J("{}"), out _) != null);

    Check("every input type is a deck type", DeckProtocol.InputTypes.All(DeckProtocol.Types.Contains));
}

// ---------------------------------------------------------------- WacOS ajustes.txt
{
    Eq("organizador with BOM", DeckWacOS.Setting("\uFEFForganizador=1\r\nmodo=completo\r\n", "organizador"), "1");
    Eq("organizador missing", DeckWacOS.Setting("\uFEFFmodo=completo\n", "organizador"), null);
    Eq("empty file", DeckWacOS.Setting("", "organizador"), null);
    Eq("comment ignored", DeckWacOS.Setting("#organizador=1\n", "organizador"), null);
    Eq("trailing spaces cut", DeckWacOS.Setting("organizador=1   \n", "organizador"), "1");
    Eq("last line wins", DeckWacOS.Setting("organizador=1\norganizador=0\n", "organizador"), "0");
    Eq("prefix key not confused", DeckWacOS.Setting("organizador_x=1\n", "organizador"), null);
    Eq("BOM-first line is the key", DeckWacOS.Setting("\uFEFForganizador=0", "organizador"), "0");
}

Console.WriteLine($"DeckSelfTest: {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
