using System.Runtime.InteropServices;

namespace Sundial.Agent;

// Raw Win32 calls. LibraryImport + pointers keeps this AOT-friendly and avoids loading WinForms/WPF.
internal static unsafe partial class Native
{
    public const uint WM_DESTROY = 0x0002, WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016,
        WM_COMMAND = 0x0111, WM_TIMER = 0x0113, WM_POWERBROADCAST = 0x0218, WM_WTSSESSION_CHANGE = 0x02B1,
        WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B, WM_APP = 0x8000;
    public const int WTS_SESSION_LOCK = 7, WTS_SESSION_UNLOCK = 8, WTS_REMOTE_CONNECT = 3;
    public const int PBT_APMSUSPEND = 4, PBT_APMRESUMEAUTOMATIC = 0x12;
    public const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    public const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    public const uint NIIF_USER = 4, NIIF_LARGE_ICON = 0x20, NIIF_RESPECT_QUIET_TIME = 0x80, NIIF_NOSOUND = 0x10;
    public const uint NIN_BALLOONUSERCLICK = 0x405;
    public const uint MF_STRING = 0, MF_GRAYED = 1, MF_SEPARATOR = 0x800;
    public const uint TPM_RIGHTBUTTON = 2, TPM_RETURNCMD = 0x100, TPM_NONOTIFY = 0x80;
    public const uint WS_POPUP = 0x80000000;
    public const int SM_CXSMICON = 49;

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public int ptX, ptY; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }
    public struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [LibraryImport("kernel32.dll")] public static partial int GlobalMemoryStatusEx(MEMORYSTATUSEX* m);

    // (used, total) physical memory in bytes.
    public static (ulong Used, ulong Total) Memory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
        return GlobalMemoryStatusEx(&m) != 0 ? (m.ullTotalPhys - m.ullAvailPhys, m.ullTotalPhys) : (0, 1);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground, lpszMenuName, lpszClassName, hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[128];
        public uint dwState, dwStateMask;
        public fixed char szInfo[256];
        public uint uVersion;
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct LASTINPUTINFO { public uint cbSize, dwTime; }

    [StructLayout(LayoutKind.Sequential)]
    public struct ICONINFO { public int fIcon, xHotspot, yHotspot; public nint hbmMask, hbmColor; }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public nint bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
        public uint c0, c1, c2, c3; // room for a color table GetDIBits might write
    }

    [LibraryImport("user32.dll")] public static partial ushort RegisterClassExW(WNDCLASSEXW* wc);
    [LibraryImport("user32.dll")] public static partial nint CreateWindowExW(uint exStyle, nint cls, nint name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [LibraryImport("user32.dll")] public static partial nint DefWindowProcW(nint hwnd, uint msg, nint w, nint l);
    [LibraryImport("user32.dll")] public static partial int GetMessageW(MSG* msg, nint hwnd, uint min, uint max);
    [LibraryImport("user32.dll")] public static partial int TranslateMessage(MSG* msg);
    [LibraryImport("user32.dll")] public static partial nint DispatchMessageW(MSG* msg);
    [LibraryImport("user32.dll")] public static partial void PostQuitMessage(int code);
    [LibraryImport("user32.dll")] public static partial int DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [LibraryImport("user32.dll")] public static partial nuint SetTimer(nint hwnd, nuint id, uint ms, nint fn);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial uint RegisterWindowMessageW(string name);
    [LibraryImport("user32.dll")] public static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] public static partial int ShowWindow(nint hwnd, int cmd);
    [LibraryImport("user32.dll")] public static partial uint GetWindowThreadProcessId(nint hwnd, uint* pid);
    [LibraryImport("user32.dll")] public static partial nint SetWinEventHook(uint min, uint max, nint mod, delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> fn, uint pid, uint tid, uint flags);
    [LibraryImport("user32.dll")] public static partial int UnhookWinEvent(nint hook);
    [LibraryImport("user32.dll")] public static partial int EnumWindows(delegate* unmanaged<nint, nint, int> fn, nint l);
    [LibraryImport("user32.dll")] public static partial int IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll")] public static partial nint GetWindow(nint hwnd, uint cmd);
    [LibraryImport("user32.dll")] public static partial nint GetWindowLongPtrW(nint hwnd, int index);
    [LibraryImport("user32.dll")] public static partial int GetWindowTextLengthW(nint hwnd);
    [LibraryImport("dwmapi.dll")] public static partial int DwmGetWindowAttribute(nint hwnd, uint attr, void* value, uint size);
    [LibraryImport("user32.dll")] public static partial int EnumChildWindows(nint parent, delegate* unmanaged<nint, nint, int> fn, nint l);
    [LibraryImport("user32.dll")] public static partial int GetLastInputInfo(LASTINPUTINFO* info);
    [LibraryImport("user32.dll")] public static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial int AppendMenuW(nint menu, uint flags, nuint id, string? text);
    [LibraryImport("user32.dll")] public static partial int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
    [LibraryImport("user32.dll")] public static partial int DestroyMenu(nint menu);
    [LibraryImport("user32.dll")] public static partial int GetCursorPos(POINT* p);
    [LibraryImport("user32.dll")] public static partial int SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int AllowSetForegroundWindow(int pid);
    [LibraryImport("user32.dll")] public static partial short GetKeyState(int vk);
    [LibraryImport("user32.dll")] public static partial int GetWindowTextW(nint hwnd, char* text, int max);
    [LibraryImport("user32.dll")] public static partial int PostMessageW(nint hwnd, uint msg, nint w, nint l);
    [LibraryImport("ole32.dll")] public static partial int CoInitializeEx(nint reserved, uint model);
    [LibraryImport("ole32.dll")] public static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* obj);
    [LibraryImport("oleaut32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial nint SysAllocString(string s);
    [LibraryImport("oleaut32.dll")] public static partial int VariantClear(void* v);
    [LibraryImport("oleaut32.dll")] public static partial void SysFreeString(nint s);
    [LibraryImport("ole32.dll")] public static partial int CoSetProxyBlanket(nint proxy, uint authn, uint authz, nint principal, uint level, uint impersonation, nint identity, uint caps);

    public static string WindowTitle(nint hwnd)
    {
        var buf = stackalloc char[512];
        return new string(buf, 0, GetWindowTextW(hwnd, buf, 512));
    }
    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial int SHLoadIndirectString(string source, char* outBuf, uint cap, nint reserved);
    public const int VK_SHIFT = 0x10;
    [LibraryImport("user32.dll")] public static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] public static partial int DestroyIcon(nint icon);
    [LibraryImport("user32.dll")] public static partial int GetIconInfo(nint icon, ICONINFO* info);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial uint PrivateExtractIconsW(string file, int index, int cx, int cy, nint* icons, uint* ids, uint count, uint flags);
    [LibraryImport("user32.dll")] public static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int ReleaseDC(nint hwnd, nint dc);

    [LibraryImport("kernel32.dll")] public static partial nint OpenProcess(uint access, int inherit, uint pid);
    [LibraryImport("kernel32.dll")] public static partial int CloseHandle(nint h);
    [LibraryImport("kernel32.dll")] public static partial int ProcessIdToSessionId(uint pid, out uint session);
    [LibraryImport("kernel32.dll")] public static partial int QueryFullProcessImageNameW(nint process, uint flags, char* name, uint* size);
    [LibraryImport("kernel32.dll")] public static partial nint GetModuleHandleW(nint name);
    [LibraryImport("kernel32.dll")] public static partial int RegisterApplicationRestart(nint commandLine, uint flags);

    [LibraryImport("shell32.dll")] public static partial int Shell_NotifyIconW(uint msg, NOTIFYICONDATAW* data);
    [LibraryImport("wtsapi32.dll")] public static partial int WTSRegisterSessionNotification(nint hwnd, uint flags);
    // Windows Security's own verdict on a provider: 0 good, 1 not monitored, 2 poor (off or out of date), 3 snoozed.
    [LibraryImport("wscapi.dll")] public static partial int WscGetSecurityProviderHealth(int providers, out int health);
    public const int WSC_FIREWALL = 1, WSC_ANTIVIRUS = 4;

    [LibraryImport("gdi32.dll")] public static partial int GetObjectW(nint obj, int size, void* buf);
    [LibraryImport("gdi32.dll")] public static partial int GetDIBits(nint dc, nint bmp, uint start, uint lines, void* bits, BITMAPINFO* info, uint usage);
    [LibraryImport("gdi32.dll")] public static partial int DeleteObject(nint obj);

    public static uint ProcessIdOf(nint hwnd)
    {
        uint pid;
        GetWindowThreadProcessId(hwnd, &pid);
        return pid;
    }

    public static string? ExePathOf(uint pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if (h == 0) return null;
        try
        {
            var buf = stackalloc char[1024];
            uint len = 1024;
            return QueryFullProcessImageNameW(h, 0, buf, &len) != 0 ? new string(buf, 0, (int)len) : null;
        }
        finally { CloseHandle(h); }
    }

    public static TimeSpan IdleTime()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)sizeof(LASTINPUTINFO) };
        if (GetLastInputInfo(&info) == 0) return TimeSpan.Zero;
        // dwTime is a 32-bit tick count; unchecked subtraction handles the 49-day wrap.
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }
}
