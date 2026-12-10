// Control Deck -> WacOS: the same window messages WacOS's own hotkeys and apps use (source-verified in the wacos
// worktree, rust-teste/shell/src/principal.rs: ShellAbrirPainel 1623-1653, WM_APP+40/+41 2011-2018, 'SJST'
// WM_COPYDATA 1703, 1738-1749 with copydata_text 1426). No WacOS code changes needed.
using System.Runtime.InteropServices;

namespace FoldLink;

static class DeckWacOS
{
    const uint WM_APP = 0x8000, WM_COPYDATA = 0x004A, SMTO_ABORTIFHUNG = 0x2;
    const uint WM_APP_WINKEY = WM_APP + 40, WM_APP_CAPTURA = WM_APP + 41;
    const long SJST = 0x534A5354;                            // 'SJST': "key=value" into ajustes.txt

    public static string AjustesPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Shell", "ajustes.txt");

    /// A value from ajustes.txt text (UTF-8 with BOM, key=value lines, '#' comments, trailing spaces cut, last wins),
    /// as comum/src/ajustes.rs interpretar() reads it. null = not set.
    public static string? Setting(string text, string key)
    {
        string? v = null;
        foreach (var raw in text.TrimStart('﻿').Split('\n'))
        {
            string s = raw.TrimEnd('\r').TrimEnd(' ');
            if (s.Length == 0 || s[0] == '#') continue;
            int eq = s.IndexOf('=');
            if (eq >= 0 && s[..eq] == key) v = s[(eq + 1)..];
        }
        return v;
    }

    public static IntPtr Window() => FindWindowW("ShellMensagens", null);
    public static bool Running => Window() != IntPtr.Zero;

    /// Sends one deck.wacos action. null = done; "not running" when WacOS has no ShellMensagens window.
    public static string? Send(string action, bool clip, IntPtr from)
    {
        IntPtr h = Window();                                 // re-found every time: WacOS restarts often
        if (h == IntPtr.Zero) return "not running";
        GetWindowThreadProcessId(h, out uint pid);
        AllowSetForegroundWindow(pid);                       // lets the panel come to the front (best effort)
        int panel = action switch { "launchpad" => 1, "mission" => 2, "spotlight" => 7, "control" => 9, "notifications" => 10, _ => 0 };
        bool ok = panel != 0 ? PostMessageW(h, RegisterWindowMessageW("ShellAbrirPainel"), panel, 0)
            : action switch
            {
                "desktop" => PostMessageW(h, WM_APP_WINKEY, 'D', 0),
                "shot.full" => PostMessageW(h, WM_APP_CAPTURA, 3, clip ? 1 : 0),
                "shot.region" => PostMessageW(h, WM_APP_CAPTURA, 4, clip ? 1 : 0),
                "shot.toolbar" => PostMessageW(h, WM_APP_CAPTURA, 5, clip ? 1 : 0),
                "stage" => ToggleStage(h, from),
                _ => false,
            };
        return ok ? null : "WacOS did not take the request";
    }

    /// Stage Manager has no panel message: flip the "organizador" setting the way the WacOS Settings app does.
    static bool ToggleStage(IntPtr h, IntPtr from)
    {
        string cur = "0";
        try { if (File.Exists(AjustesPath)) cur = Setting(File.ReadAllText(AjustesPath), "organizador") ?? "0"; } catch { }
        string kv = "organizador=" + (cur == "1" ? "0" : "1") + "\0";   // WacOS trims the trailing NUL
        IntPtr data = Marshal.StringToHGlobalUni(kv);
        try
        {
            var cd = new COPYDATASTRUCT { dwData = (IntPtr)SJST, cbData = kv.Length * 2, lpData = data };
            return SendMessageTimeoutW(h, WM_COPYDATA, from, ref cd, SMTO_ABORTIFHUNG, 2000, out var r) != IntPtr.Zero && r == 1;
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, nint w, nint l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")]
    static extern IntPtr SendMessageTimeoutW(IntPtr h, uint msg, IntPtr w, ref COPYDATASTRUCT l, uint flags, uint timeout, out nint result);
}
