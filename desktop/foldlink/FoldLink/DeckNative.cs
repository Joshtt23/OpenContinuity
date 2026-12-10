// Control Deck: the Win32 calls that actually move the pointer and type (the decisions are in DeckInput.cs).
// FoldLink is PerMonitorV2-aware (FoldLink.csproj), so cursor positions, monitor rectangles and the virtual-screen
// metrics below are all physical pixels, the same space SendInput's MOUSEEVENTF_VIRTUALDESK maps onto.
//
// UIPI (User Interface Privilege Isolation): FoldLink runs at medium integrity, and Windows silently drops input that
// a lower-integrity process injects into a higher-integrity (elevated, "Run as administrator") window. SendInput still
// reports success. There is no supported way around it short of running FoldLink elevated or with uiAccess (signed,
// installed in Program Files), which we don't want for a network-facing process. So we only detect it best-effort
// (BlocksInput) and tell the phone once per window.
using System.Runtime.InteropServices;

namespace FoldLink;

static class DeckNative
{
    public static bool Send(INPUT[] inputs) =>
        inputs.Length == 0 || SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;

    public static (int x, int y) Cursor() => GetCursorPos(out var p) ? (p.X, p.Y) : (0, 0);
    public static void SetCursor(int x, int y) => SetCursorPos(x, y);

    public static Rect VirtualScreen()
    {
        int x = GetSystemMetrics(76), y = GetSystemMetrics(77);   // SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN
        return new Rect(x, y, x + GetSystemMetrics(78), y + GetSystemMetrics(79));
    }

    /// Monitors in deck.config order (DeckInput.Order).
    public static List<DeckMonitor> Monitors()
    {
        var list = new List<DeckMonitor>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(h, ref mi))
                list.Add(new DeckMonitor(mi.szDevice.TrimStart('\\', '.'), new Rect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom), (mi.dwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return DeckInput.Order(list);
    }

    public static IntPtr Foreground() => GetForegroundWindow();

    static readonly int? OwnIntegrity = Integrity(GetCurrentProcess());

    /// Does UIPI drop our input to this window? Yes when its process runs at a higher integrity level than FoldLink.
    /// Access denied while asking also means "probably higher" (protected and admin processes refuse us).
    public static bool BlocksInput(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || GetWindowThreadProcessId(hwnd, out uint pid) == 0) return false;
        IntPtr proc = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, pid);
        if (proc == IntPtr.Zero) return Marshal.GetLastWin32Error() == 5;
        try
        {
            int? theirs = Integrity(proc);
            if (theirs == null) return Marshal.GetLastWin32Error() == 5;
            return OwnIntegrity is int own && theirs > own;
        }
        finally { CloseHandle(proc); }
    }

    /// The process's mandatory integrity level RID (0x2000 medium, 0x3000 high, 0x4000 system), null if unreadable.
    static int? Integrity(IntPtr proc)
    {
        if (!OpenProcessToken(proc, 0x0008 /*TOKEN_QUERY*/, out IntPtr tok)) return null;
        IntPtr buf = Marshal.AllocHGlobal(256);
        try
        {
            if (!GetTokenInformation(tok, 25 /*TokenIntegrityLevel*/, buf, 256, out _)) return null;
            IntPtr sid = Marshal.ReadIntPtr(buf);             // TOKEN_MANDATORY_LABEL.Label.Sid
            int n = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return n == 0 ? null : Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(n - 1)));
        }
        finally { Marshal.FreeHGlobal(buf); CloseHandle(tok); }
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }
    delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr h, ref MONITORINFOEX mi);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr tok, int cls, IntPtr info, int len, out int ret);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint i);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
