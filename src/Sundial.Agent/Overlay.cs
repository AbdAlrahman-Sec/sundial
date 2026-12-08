using System.Runtime.InteropServices;

namespace Sundial.Agent;

// The stats strip on top of everything: CPU, GPU, VRAM and RAM, with CPU/GPU temperatures when known.
// Plain GDI on a small layered window that clicks pass through. It only exists while shown: hidden, it costs nothing.
internal static unsafe partial class Overlay
{
    public static string Corner = "topright"; // topleft | topright | bottomleft | bottomright, on the primary screen

    const uint TimerId = 1, Background = 0x00181818; // COLORREF is 0x00BBGGRR
    static nint _hwnd, _font, _brush;
    static SystemStats? _sys; // its own, so the 30 s history samples keep their own CPU deltas
    static Temps? _temps;
    static List<(string Label, string Value)> _parts = [];
    static string _shownCorner = "";

    public static bool Visible => _hwnd != 0;

    public static void Show(bool on, Temps temps)
    {
        if (on && _hwnd != 0 && _shownCorner != Corner) Place(); // corner changed in Settings
        if (on == (_hwnd != 0)) return;
        if (on) Create(temps); else Destroy();
    }

    static void Create(Temps temps)
    {
        _temps = temps;
        _sys = new SystemStats();
        var cls = Marshal.StringToHGlobalUni("Sundial.Overlay"); // registered once, lives for the process
        var wc = new Native.WNDCLASSEXW { cbSize = (uint)sizeof(Native.WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = Native.GetModuleHandleW(0), lpszClassName = cls };
        Native.RegisterClassExW(&wc); // fails harmlessly when already registered
        // Sharp text on high-DPI screens for this window only; the rest of the agent keeps its DPI mode.
        var old = SetThreadDpiAwarenessContext(-4); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
        _hwnd = Native.CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE,
            cls, cls, Native.WS_POPUP, 0, 0, 1, 1, 0, 0, wc.hInstance, 0);
        SetThreadDpiAwarenessContext(old);
        if (_hwnd == 0) { Destroy(); return; }
        SetLayeredWindowAttributes(_hwnd, 0, 225, LWA_ALPHA);
        _brush = CreateSolidBrush(Background);
        Update();
        Native.ShowWindow(_hwnd, 4); // SW_SHOWNOACTIVATE
        Native.SetTimer(_hwnd, TimerId, 1000, 0);
    }

    static void Destroy()
    {
        if (_hwnd != 0) Native.DestroyWindow(_hwnd);
        if (_font != 0) DeleteObject(_font);
        if (_brush != 0) DeleteObject(_brush);
        _sys?.Dispose();
        (_hwnd, _font, _brush, _sys, _shownCorner) = (0, 0, 0, null, "");
    }

    // Once a second: read, size the strip to the text, keep it on top (a game may have taken the top since).
    static void Update()
    {
        if (_sys == null) return;
        var (cpuT, gpuT) = _temps?.CpuGpu() ?? (null, null);
        var (used, total) = _sys.Memory();
        _parts = Parts(_sys.Cpu(), _sys.Gpu(), _sys.Vram(), used / total, cpuT, gpuT);
        Place();
        InvalidateRect(_hwnd, 0, 0);
    }

    public static List<(string, string)> Parts(double cpu, double? gpu, (double Used, double? Total)? vram, double ram, double? cpuT, double? gpuT)
    {
        static string Deg(double? t) => t is { } c ? $"  {c:0}°" : "";
        var parts = new List<(string, string)> { ("CPU", $"{cpu * 100:0}%" + Deg(cpuT)) };
        if (gpu is { } g) parts.Add(("GPU", $"{g * 100:0}%" + Deg(gpuT)));
        if (vram is { } v) parts.Add(("VRAM", v.Total is > 0 and var t ? $"{v.Used / t * 100:0}%" : $"{v.Used:0.0} GB"));
        parts.Add(("RAM", $"{ram * 100:0}%"));
        return parts;
    }

    static void Place()
    {
        // Screen coordinates in real pixels, like the window itself; the agent's own thread is DPI-unaware.
        var old = SetThreadDpiAwarenessContext(-4);
        try { PlaceAware(); } finally { SetThreadDpiAwarenessContext(old); }
    }

    static void PlaceAware()
    {
        uint dpi = GetDpiForWindow(_hwnd) is > 0 and var d ? d : 96;
        int S(int px) => (int)(px * dpi / 96);
        if (_font == 0) _font = CreateFontW(-S(14), 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI"); // semibold, ClearType
        var (w, h) = Measure(S);
        RECT work;
        SystemParametersInfoW(SPI_GETWORKAREA, 0, &work, 0);
        int m = S(8);
        int x = Corner.EndsWith("left") ? work.Left + m : work.Right - w - m;
        int y = Corner.StartsWith("top") ? work.Top + m : work.Bottom - h - m;
        SetWindowPos(_hwnd, -1, x, y, w, h, SWP_NOACTIVATE); // HWND_TOPMOST
        SetWindowRgn(_hwnd, CreateRoundRectRgn(0, 0, w + 1, h + 1, S(10), S(10)), 1); // the window owns the region from here
        _shownCorner = Corner;
    }

    // Width and height of the strip: padding, then "LABEL value" pairs with a gap between them.
    static (int W, int H) Measure(Func<int, int> s)
    {
        var dc = GetDC(_hwnd);
        var old = SelectObject(dc, _font);
        int w = s(12), h = 0;
        foreach (var (label, value) in _parts)
        {
            var (lw, lh) = Text(dc, label);
            var (vw, _) = Text(dc, value);
            w += lw + s(6) + vw + s(16);
            h = Math.Max(h, lh);
        }
        SelectObject(dc, old);
        ReleaseDC(_hwnd, dc);
        return (w - s(16) + s(12), h + s(10));
    }

    static (int, int) Text(nint dc, string t)
    {
        SIZE sz;
        fixed (char* p = t) GetTextExtentPoint32W(dc, p, t.Length, &sz);
        return (sz.cx, sz.cy);
    }

    static void Paint(nint hwnd)
    {
        PAINTSTRUCT ps;
        var dc = BeginPaint(hwnd, &ps);
        uint dpi = GetDpiForWindow(hwnd) is > 0 and var d ? d : 96;
        int S(int px) => (int)(px * dpi / 96);
        RECT r;
        GetClientRect(hwnd, &r);
        FillRect(dc, &r, _brush);
        var old = SelectObject(dc, _font);
        SetBkMode(dc, 1); // TRANSPARENT
        int x = S(12), y = S(5);
        foreach (var (label, value) in _parts)
        {
            SetTextColor(dc, 0x009A9A9A);
            fixed (char* p = label) TextOutW(dc, x, y, p, label.Length);
            x += Text(dc, label).Item1 + S(6);
            SetTextColor(dc, 0x00FFFFFF);
            fixed (char* p = value) TextOutW(dc, x, y, p, value.Length);
            x += Text(dc, value).Item1 + S(16);
        }
        SelectObject(dc, old);
        EndPaint(hwnd, &ps);
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            switch (msg)
            {
                case 0x0113: Update(); return 0; // WM_TIMER
                case 0x000F: Paint(hwnd); return 0; // WM_PAINT
                case 0x0014: return 1; // WM_ERASEBKGND: painted in full by WM_PAINT, so no flicker
                case 0x02E0: DeleteObject(_font); _font = 0; Place(); return 0; // WM_DPICHANGED: new font size too
            }
        }
        catch (Exception) { } // must not cross back into Win32; the next tick tries again
        return Native.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    const uint WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x8000000;
    const uint LWA_ALPHA = 2, SWP_NOACTIVATE = 0x10, SPI_GETWORKAREA = 0x30;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct PAINTSTRUCT { public nint hdc; public int fErase; public RECT rcPaint; public int fRestore, fIncUpdate; public fixed byte rgbReserved[32]; }

    [LibraryImport("user32.dll")] private static partial nint SetThreadDpiAwarenessContext(nint context);
    [LibraryImport("user32.dll")] private static partial uint GetDpiForWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [LibraryImport("user32.dll")] private static partial int SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [LibraryImport("user32.dll")] private static partial int SetWindowRgn(nint hwnd, nint rgn, int redraw);
    [LibraryImport("user32.dll")] private static partial int SystemParametersInfoW(uint action, uint param, void* data, uint winIni);
    [LibraryImport("user32.dll")] private static partial int InvalidateRect(nint hwnd, nint rect, int erase);
    [LibraryImport("user32.dll")] private static partial nint BeginPaint(nint hwnd, PAINTSTRUCT* ps);
    [LibraryImport("user32.dll")] private static partial int EndPaint(nint hwnd, PAINTSTRUCT* ps);
    [LibraryImport("user32.dll")] private static partial int GetClientRect(nint hwnd, RECT* r);
    [LibraryImport("user32.dll")] private static partial int FillRect(nint dc, RECT* r, nint brush);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    [LibraryImport("gdi32.dll")] private static partial nint CreateSolidBrush(uint color);
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFontW(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] private static partial int DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] private static partial uint SetTextColor(nint dc, uint color);
    [LibraryImport("gdi32.dll")] private static partial int SetBkMode(nint dc, int mode);
    [LibraryImport("gdi32.dll")] private static partial int TextOutW(nint dc, int x, int y, char* text, int length);
    [LibraryImport("gdi32.dll")] private static partial int GetTextExtentPoint32W(nint dc, char* text, int length, SIZE* size);
}
