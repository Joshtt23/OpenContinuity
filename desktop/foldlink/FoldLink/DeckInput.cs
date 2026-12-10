// Control Deck input: pure functions only (no WinForms, no Win32 calls) so DeckSelfTest can check them without sending
// anything. DeckNative.cs is what actually calls SendInput.
using System.Runtime.InteropServices;

namespace FoldLink;

[StructLayout(LayoutKind.Sequential)]
struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

[StructLayout(LayoutKind.Sequential)]
struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

[StructLayout(LayoutKind.Explicit)]
struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

[StructLayout(LayoutKind.Sequential)]
struct INPUT { public uint type; public InputUnion u; }

/// A screen rectangle in physical pixels; Right and Bottom are exclusive (like RECT).
readonly record struct Rect(int Left, int Top, int Right, int Bottom)
{
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

sealed record DeckMonitor(string Name, Rect Bounds, bool Primary);

/// Adds fractional deltas and hands out whole units, keeping the remainder (slow trackpad moves still add up).
sealed class Accumulator
{
    double _rem;
    public int Take(double d)
    {
        _rem += d;
        int i = (int)Math.Truncate(_rem);
        _rem -= i;
        return i;
    }
    public void Reset() => _rem = 0;
}

/// Mouse buttons the phone has pressed and not released (deck.click down without up), so a closed deck or a
/// dropped link never leaves a button held on the PC.
sealed class HeldButtons
{
    readonly List<string> _down = new();
    public int Count => _down.Count;
    public void Track(string button, string action)
    {
        if (action == "down" && !_down.Contains(button)) _down.Add(button);
        else if (action is "up" or "click") _down.Remove(button);
    }
    /// The UP events for everything still held; forgets them.
    public INPUT[] Release()
    {
        var ups = _down.SelectMany(b => DeckInput.Click(b, "up", 1)).ToArray();
        _down.Clear();
        return ups;
    }
}

static class DeckInput
{
    public const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_UNICODE = 0x4;
    public const uint MOUSEEVENTF_MOVE = 0x1, MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4,
        MOUSEEVENTF_RIGHTDOWN = 0x8, MOUSEEVENTF_RIGHTUP = 0x10, MOUSEEVENTF_MIDDLEDOWN = 0x20, MOUSEEVENTF_MIDDLEUP = 0x40,
        MOUSEEVENTF_WHEEL = 0x800, MOUSEEVENTF_HWHEEL = 0x1000, MOUSEEVENTF_VIRTUALDESK = 0x4000, MOUSEEVENTF_ABSOLUTE = 0x8000;
    public const ushort VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12,
        VK_ESCAPE = 0x1B, VK_SPACE = 0x20, VK_LWIN = 0x5B;

    // ---------------------------------------------------------------- pointer
    /// Where a relative move of (dx, dy) from (x, y) lands: the target is clamped into the monitor nearest to it
    /// (what MonitorFromPoint MONITOR_DEFAULTTONEAREST picks), so the pointer crosses between touching monitors but
    /// never ends up in a gap of a non-rectangular layout or off the outer edge.
    public static (int x, int y) MoveTarget(int x, int y, int dx, int dy, IReadOnlyList<Rect> monitors)
    {
        long tx = (long)x + dx, ty = (long)y + dy;
        if (monitors.Count == 0) return ((int)tx, (int)ty);
        Rect best = monitors[0]; long bestD = long.MaxValue;
        foreach (var r in monitors)
        {
            long ox = tx < r.Left ? r.Left - tx : tx >= r.Right ? tx - (r.Right - 1) : 0;
            long oy = ty < r.Top ? r.Top - ty : ty >= r.Bottom ? ty - (r.Bottom - 1) : 0;
            long d = ox * ox + oy * oy;
            if (d < bestD) { bestD = d; best = r; }
        }
        return ((int)Math.Clamp(tx, best.Left, best.Right - 1), (int)Math.Clamp(ty, best.Top, best.Bottom - 1));
    }

    /// A physical pixel to MOUSEEVENTF_ABSOLUTE|VIRTUALDESK units (0..65535 across the virtual screen), rounded so
    /// Windows maps it back to the same pixel.
    public static (int nx, int ny) Normalise(int x, int y, Rect virt)
    {
        static int N(int p, int origin, int size)
        {
            if (size <= 1) return 0;
            long v = ((long)(p - origin) * 65535 + (size - 1) / 2) / (size - 1);
            return (int)Math.Clamp(v, 0, 65535);
        }
        return (N(x, virt.Left, virt.Right - virt.Left), N(y, virt.Top, virt.Bottom - virt.Top));
    }

    /// The order the PC lists monitors to the phone (deck.config index): primary first, then left to right, top to bottom.
    public static List<DeckMonitor> Order(IEnumerable<DeckMonitor> mons) =>
        mons.OrderByDescending(m => m.Primary).ThenBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();

    public static INPUT Move(int nx, int ny) => Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, 0, nx, ny);

    /// button left|right|middle, action click|down|up, count 1..2 (validated by DeckProtocol).
    public static INPUT[] Click(string button, string action, int count)
    {
        var (down, up) = button switch
        {
            "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
        };
        if (action == "down") return new[] { Mouse(down, 0) };
        if (action == "up") return new[] { Mouse(up, 0) };
        var list = new List<INPUT>();
        for (int i = 0; i < count; i++) { list.Add(Mouse(down, 0)); list.Add(Mouse(up, 0)); }
        return list.ToArray();
    }

    /// Wheel deltas (120 = one notch). Positive dy scrolls up (wheel away from the user), positive dx scrolls right.
    public static INPUT[] Wheel(int dx, int dy)
    {
        var list = new List<INPUT>();
        if (dy != 0) list.Add(Mouse(MOUSEEVENTF_WHEEL, unchecked((uint)dy)));
        if (dx != 0) list.Add(Mouse(MOUSEEVENTF_HWHEEL, unchecked((uint)dx)));
        return list.ToArray();
    }

    static INPUT Mouse(uint flags, uint data, int dx = 0, int dy = 0) =>
        new() { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } } };

    // ---------------------------------------------------------------- keyboard
    static readonly Dictionary<string, ushort> Modifiers = new()
    {
        ["ctrl"] = VK_CONTROL, ["control"] = VK_CONTROL, ["alt"] = VK_MENU, ["option"] = VK_MENU, ["shift"] = VK_SHIFT,
        ["win"] = VK_LWIN, ["cmd"] = VK_LWIN, ["command"] = VK_LWIN, ["meta"] = VK_LWIN, ["super"] = VK_LWIN,
    };
    static readonly ushort[] ModifierOrder = { VK_CONTROL, VK_MENU, VK_SHIFT, VK_LWIN };

    static readonly Dictionary<string, ushort> Keys = BuildKeys();
    static Dictionary<string, ushort> BuildKeys()
    {
        var k = new Dictionary<string, ushort>
        {
            ["esc"] = VK_ESCAPE, ["escape"] = VK_ESCAPE, ["tab"] = VK_TAB, ["enter"] = VK_RETURN, ["return"] = VK_RETURN,
            ["space"] = VK_SPACE, ["backspace"] = VK_BACK, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D,
            ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
            ["printscreen"] = 0x2C, ["prtsc"] = 0x2C, ["pause"] = 0x13, ["capslock"] = 0x14, ["menu"] = 0x5D, ["apps"] = 0x5D,
            ["volumemute"] = 0xAD, ["volumedown"] = 0xAE, ["volumeup"] = 0xAF,
            ["medianext"] = 0xB0, ["mediaprev"] = 0xB1, ["mediastop"] = 0xB2, ["mediaplaypause"] = 0xB3,
            [";"] = 0xBA, ["semicolon"] = 0xBA, ["="] = 0xBB, ["equals"] = 0xBB, ["plus"] = 0xBB, [","] = 0xBC, ["comma"] = 0xBC,
            ["-"] = 0xBD, ["minus"] = 0xBD, ["."] = 0xBE, ["period"] = 0xBE, ["/"] = 0xBF, ["slash"] = 0xBF, ["`"] = 0xC0,
            ["["] = 0xDB, ["\\"] = 0xDC, ["backslash"] = 0xDC, ["]"] = 0xDD, ["'"] = 0xDE, ["quote"] = 0xDE,
        };
        for (char c = 'a'; c <= 'z'; c++) k[c.ToString()] = (ushort)char.ToUpperInvariant(c);
        for (char c = '0'; c <= '9'; c++) k[c.ToString()] = c;
        for (int i = 1; i <= 24; i++) k["f" + i] = (ushort)(0x70 + i - 1);
        return k;
    }

    /// "ctrl+shift+t", "win+d", "alt+f4", "win" -> virtual keys in press order (modifiers first, the key last).
    /// Case and spaces around '+' don't matter. At most one non-modifier key.
    public static bool TryParseCombo(string? s, out ushort[] keys)
    {
        keys = Array.Empty<ushort>();
        if (string.IsNullOrWhiteSpace(s) || s.Length > 64) return false;
        var mods = new HashSet<ushort>();
        ushort? key = null;
        foreach (var raw in s.Split('+'))
        {
            string t = raw.Trim().ToLowerInvariant();
            if (Modifiers.TryGetValue(t, out var m)) mods.Add(m);
            else if (Keys.TryGetValue(t, out var k) && key == null) key = k;
            else return false;                               // empty part ("ctrl++"), unknown name or a second key
        }
        var list = ModifierOrder.Where(mods.Contains).ToList();
        if (key is ushort kk) list.Add(kk);
        keys = list.ToArray();
        return keys.Length > 0;
    }

    /// deck.key names (the fixed enum of the trackpad keyboard bar).
    public static readonly string[] SpecialKeys =
        { "esc", "tab", "enter", "backspace", "delete", "left", "right", "up", "down", "home", "end", "pageup", "pagedown", "space",
          "f1", "f2", "f3", "f4", "f5", "f6", "f7", "f8", "f9", "f10", "f11", "f12" };
    public static readonly string[] ModifierNames = { "ctrl", "alt", "shift", "win" };

    public static ushort KeyCode(string name) => Keys[name];
    public static ushort ModifierCode(string name) => Modifiers[name];

    /// Press the keys in order, release them in reverse.
    public static INPUT[] Chord(ushort[] keys)
    {
        var list = new List<INPUT>();
        foreach (var k in keys) list.Add(Key(k, false));
        for (int i = keys.Length - 1; i >= 0; i--) list.Add(Key(keys[i], true));
        return list.ToArray();
    }

    /// Typed text: one KEYEVENTF_UNICODE down/up per UTF-16 unit (a surrogate pair is two units, in order), newline as
    /// Enter, tab as Tab; other control characters are dropped.
    public static INPUT[] Text(string s)
    {
        var list = new List<INPUT>(s.Length * 2);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\r' && i + 1 < s.Length && s[i + 1] == '\n') continue;   // CRLF = one Enter
            if (c == '\n' || c == '\r' || c == '\t')
            {
                ushort vk = c == '\t' ? VK_TAB : VK_RETURN;
                list.Add(Key(vk, false)); list.Add(Key(vk, true));
                continue;
            }
            if (c < 0x20 || c == 0x7F) continue;
            list.Add(Unicode(c, false)); list.Add(Unicode(c, true));
        }
        return list.ToArray();
    }

    /// Keys that need KEYEVENTF_EXTENDEDKEY (E0 prefix): the navigation block, Win, Apps, Print Screen, media keys.
    public static bool IsExtended(ushort vk) =>
        vk is >= 0x21 and <= 0x28 || vk is 0x2C or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or 0x90 || vk is >= 0xA6 and <= 0xB7;

    static INPUT Key(ushort vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (IsExtended(vk) ? KEYEVENTF_EXTENDEDKEY : 0) } },
    };

    static INPUT Unicode(char c, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0) } },
    };
}
