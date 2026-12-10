// Reads the address bar of a browser window through UI Automation (read-only; used by HandoffFeature).
// Uses the native IUIAutomation COM API through a minimal hand-written interop (vtable order checked against
// UIAutomationClient.h, Windows SDK 10.0.22621) instead of UseWPF/UIAutomationClient.dll: no csproj change, no
// WPF implicit usings (System.Windows.Application would clash with WinForms' Application).
//   Chromium (Edge, Chrome, Brave, Vivaldi, Opera): the first Edit control in the window is the omnibox.
//   Firefox: the Edit with AutomationId "urlbar-input".
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FoldLink;

static class BrowserUrl
{
    public sealed record Result(string Url, string Title, string Browser);

    static readonly Dictionary<string, string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["msedge"] = "Microsoft Edge", ["chrome"] = "Google Chrome", ["firefox"] = "Mozilla Firefox",
        ["brave"] = "Brave", ["vivaldi"] = "Vivaldi", ["opera"] = "Opera",
    };

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);

    static string? ProcessName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid == Environment.ProcessId) return null;
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; } catch { return null; }
    }

    public static bool IsBrowser(IntPtr hwnd) => ProcessName(hwnd) is { } n && Browsers.ContainsKey(n);

    /// The tab's URL as the address bar shows it (may lack the scheme) and the page title; null if not readable.
    public static Result? Read(IntPtr hwnd)
    {
        string? proc = ProcessName(hwnd);
        if (proc == null || !Browsers.TryGetValue(proc, out string? browser) || !IsWindow(hwnd)) return null;
        var sb = new StringBuilder(1024);
        GetWindowText(hwnd, sb, sb.Capacity);
        string title = PageTitle(sb.ToString());

        var uia = (IUIAutomation)new CUIAutomation();
        var com = new List<object> { uia };
        try
        {
            if (uia.ElementFromHandle(hwnd, out var window) != 0 || window == null) return null;
            com.Add(window);
            bool firefox = proc.Equals("firefox", StringComparison.OrdinalIgnoreCase);
            if (uia.CreatePropertyCondition(firefox ? UIA_AutomationIdPropertyId : UIA_ControlTypePropertyId,
                                            firefox ? "urlbar-input" : UIA_EditControlTypeId, out var cond) != 0 || cond == null) return null;
            com.Add(cond);
            // Chromium: look in the toolbar first (the omnibox lives there), so page content is never searched
            IUIAutomationElement scope = window;
            if (!firefox && uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_ToolBarControlTypeId, out var barCond) == 0 && barCond != null)
            {
                com.Add(barCond);
                if (window.FindFirst(TreeScope_Descendants, barCond, out var bar) == 0 && bar != null)
                {
                    com.Add(bar);
                    if (bar.FindFirst(TreeScope_Descendants, cond, out var inBar) == 0 && inBar != null) { com.Add(inBar); scope = bar; }
                    else Paths.Log("handoff: no Edit in the first toolbar; searching the whole window");
                }
            }
            if (scope.FindFirst(TreeScope_Descendants, cond, out var edit) != 0 || edit == null) return null;
            com.Add(edit);
            if (edit.GetCurrentPropertyValue(UIA_ValueValuePropertyId, out object? value) != 0) return null;
            return value is string s && s.Length > 0 ? new Result(s, title, browser) : null;
        }
        finally
        {
            foreach (var o in com) try { Marshal.ReleaseComObject(o); } catch { }
        }
    }

    /// "Page - Google Chrome", "Page - Personal - Microsoft Edge", "Page — Mozilla Firefox" -> "Page".
    public static string PageTitle(string windowTitle)
    {
        string t = windowTitle.Replace("​", "").Trim();
        // the last " - " / " — " whose remainder names the browser
        var cut = new[] { " - ", " — " }
            .Select(sep => (sep, i: t.LastIndexOf(sep, StringComparison.Ordinal)))
            .Where(x => x.i > 0 && Browsers.Values.Any(b => t[(x.i + x.sep.Length)..].Contains(b, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.i).FirstOrDefault();
        if (cut.sep != null)
        {
            t = t[..cut.i];
            int j = t.LastIndexOf(" - ", StringComparison.Ordinal);   // Edge adds the profile: "Page - Personal - Microsoft Edge"
            if (j > 0 && windowTitle.Contains("Edge") && new[] { "Personal", "Work", "Profile" }.Any(p => t[(j + 3)..].StartsWith(p))) t = t[..j];
        }
        return t.Trim();
    }

    const int TreeScope_Descendants = 4;
    const int UIA_ControlTypePropertyId = 30003, UIA_AutomationIdPropertyId = 30011, UIA_ValueValuePropertyId = 30045;
    const int UIA_EditControlTypeId = 50004, UIA_ToolBarControlTypeId = 50021;

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    class CUIAutomation { }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationCondition { }

    // Only the methods we call are typed; the others are placeholders that keep the vtable order. Never call them.
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomation
    {
        void _CompareElements(); void _CompareRuntimeIds(); void _GetRootElement();
        [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement? element);
        void _ElementFromPoint(); void _GetFocusedElement(); void _GetRootElementBuildCache(); void _ElementFromHandleBuildCache();
        void _ElementFromPointBuildCache(); void _GetFocusedElementBuildCache(); void _CreateTreeWalker();
        void _ControlViewWalker(); void _ContentViewWalker(); void _RawViewWalker(); void _RawViewCondition();
        void _ControlViewCondition(); void _ContentViewCondition(); void _CreateCacheRequest(); void _CreateTrueCondition();
        void _CreateFalseCondition();
        [PreserveSig] int CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value, out IUIAutomationCondition? condition);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElement
    {
        void _SetFocus(); void _GetRuntimeId();
        [PreserveSig] int FindFirst(int scope, IUIAutomationCondition condition, out IUIAutomationElement? found);
        void _FindAll(); void _FindFirstBuildCache(); void _FindAllBuildCache(); void _BuildUpdatedCache();
        [PreserveSig] int GetCurrentPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object? value);
    }
}
