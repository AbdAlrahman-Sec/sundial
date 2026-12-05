namespace Sundial.Agent;

// The windows the taskbar would show: visible (minimized counts), not owned by another window, not a tool window, titled.
// shortcut: an app closed to the tray has no such window, so it doesn't count as open; upgrade by also matching running processes.
internal static unsafe class OpenWindows
{
    const uint GW_OWNER = 4, DWMWA_CLOAKED = 14;
    const int GWL_EXSTYLE = -20;
    const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;

    [ThreadStatic] static List<nint>? _found;

    public static List<nint> List()
    {
        _found = [];
        Native.EnumWindows(&Each, 0);
        return _found;
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    static int Each(nint hwnd, nint _)
    {
        if (Native.IsWindowVisible(hwnd) == 0 || Native.GetWindowTextLengthW(hwnd) == 0) return 1;
        long ex = Native.GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
        if ((ex & WS_EX_TOOLWINDOW) != 0) return 1;
        if (Native.GetWindow(hwnd, GW_OWNER) != 0 && (ex & WS_EX_APPWINDOW) == 0) return 1;
        // Cloaked: suspended Store apps and windows on other virtual desktops.
        int cloaked = 0;
        if (Native.DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, &cloaked, 4) == 0 && cloaked != 0) return 1;
        _found!.Add(hwnd);
        return 1;
    }
}
