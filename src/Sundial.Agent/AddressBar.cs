using System.Runtime.InteropServices;
using static Sundial.Agent.Native;

namespace Sundial.Agent;

// Reads the address bar of the browser in front through UI Automation (the screen-reader interface), on its own thread:
// a slow or hung browser can then never hold up tracking. Raw COM vtable calls keep the agent free of WPF.
// The main thread asks with Watch and reads with Get; a changed address is announced with a posted message.
internal static unsafe partial class AddressBar
{
    // A window where no address bar was found: use the title instead.
    public const string NoBar = "\0";
    // A private window: nothing about it is kept.
    public const string Private = "\u0001";

    const int UIA_ControlTypePropertyId = 30003, UIA_HasKeyboardFocusPropertyId = 30008, UIA_AutomationIdPropertyId = 30011,
        UIA_ValueValuePropertyId = 30045, UIA_EditControlTypeId = 50004, TreeScope_Descendants = 4;
    const ushort VT_I4 = 3, VT_BSTR = 8, VT_BOOL = 11;

    // 64-bit VARIANT. A VARIANT argument "by value" is passed by address on x64 and ARM64, so pointers are declared below.
    [StructLayout(LayoutKind.Sequential)]
    struct VARIANT { public ushort vt, r1, r2, r3; public nint a, b; }

    static readonly object Gate = new();
    static readonly Dictionary<nint, string> Seen = new(); // window → last address (or NoBar)
    static readonly AutoResetEvent Wake = new(false);
    static nint _watch, _notify;
    static bool _gecko;
    static uint _message;

    public static void Start(nint notify, uint message)
    {
        (_notify, _message) = (notify, message);
        new Thread(Loop) { IsBackground = true, Name = "address bar" }.Start();
    }

    // The browser window in front, or 0 when no browser is.
    public static void Watch(nint hwnd, bool gecko)
    {
        lock (Gate)
        {
            if (_watch == hwnd) return;
            (_watch, _gecko) = (hwnd, gecko);
        }
        Wake.Set();
    }

    // null: not read yet (within a second of the window coming to front).
    public static string? Get(nint hwnd)
    {
        lock (Gate) return Seen.GetValueOrDefault(hwnd);
    }

    static void Loop()
    {
        try
        {
            if (CoInitializeEx(0, 0) < 0) return; // COINIT_MULTITHREADED
            var clsid = new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"); // CUIAutomation
            var iid = new Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");   // IUIAutomation
            nint uia;
            if (CoCreateInstance(&clsid, 0, 1, &iid, &uia) < 0) return;

            nint barWindow = 0, bar = 0;
            while (true)
            {
                Wake.WaitOne(1000);
                nint hwnd;
                bool gecko;
                lock (Gate) (hwnd, gecko) = (_watch, _gecko);
                if (hwnd == 0) continue;
                lock (Gate)
                    if (Seen.GetValueOrDefault(hwnd) == Private) continue; // and stays so until it is closed

                if (hwnd != barWindow || bar == 0)
                {
                    Release(bar);
                    bar = Find(uia, hwnd, gecko);
                    barWindow = hwnd;
                }
                string? value = null;
                bool focused = false;
                if (bar != 0 && !Read(bar, out value, out focused)) { Release(bar); bar = 0; } // toolbar rebuilt: found again next round
                if (focused) continue; // the user is typing an address: not there yet

                var result = bar != 0 ? value ?? "" : NoBar;
                lock (Gate)
                    if (Seen.TryGetValue(hwnd, out var old) && old == result) continue;
                if (!gecko && Sites.IsPrivateName(NameOf(hwnd))) result = Private;
                lock (Gate)
                {
                    if (Seen.Count > 64) Seen.Clear(); // closed windows
                    Seen[hwnd] = result;
                }
                PostMessageW(_notify, _message, 0, 0);
            }
        }
        catch (Exception) { } // reading addresses is extra detail: without it, sites come from titles
    }

    // Dev check (--address): what the reader would see in one window, read once on this thread.
    public static string ReadOnce(nint hwnd, bool gecko)
    {
        CoInitializeEx(0, 0);
        var clsid = new Guid("ff48dba4-60ef-4201-aa87-54103eef594e");
        var iid = new Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");
        nint uia;
        if (CoCreateInstance(&clsid, 0, 1, &iid, &uia) < 0) return "(no UI Automation)";
        if (!gecko && Sites.IsPrivateName(NameOf(hwnd))) { Release(uia); return "(private window)"; }
        var bar = Find(uia, hwnd, gecko);
        try { return bar == 0 ? "(no address bar)" : Read(bar, out var v, out var f) ? $"{v}{(f ? "  [typing]" : "")}" : "(unreadable)"; }
        finally { Release(bar); Release(uia); }
    }

    // The address bar: Firefox-family browsers give it a fixed id; in Chromium ones it is the first edit box.
    static nint Find(nint uia, nint hwnd, bool gecko)
    {
        nint root = 0, cond = 0, found = 0;
        try
        {
            if (((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(uia, 6))(uia, hwnd, &root) < 0 || root == 0) return 0; // ElementFromHandle
            var v = new VARIANT();
            if (gecko) { v.vt = VT_BSTR; v.a = SysAllocString("urlbar-input"); }
            else { v.vt = VT_I4; v.a = UIA_EditControlTypeId; }
            int hr = ((delegate* unmanaged[Stdcall]<nint, int, VARIANT*, nint*, int>)Slot(uia, 23))( // CreatePropertyCondition
                uia, gecko ? UIA_AutomationIdPropertyId : UIA_ControlTypePropertyId, &v, &cond);
            VariantClear(&v);
            if (hr < 0) return 0;
            ((delegate* unmanaged[Stdcall]<nint, int, nint, nint*, int>)Slot(root, 5))(root, TreeScope_Descendants, cond, &found); // FindFirst
            return found;
        }
        finally { Release(root); Release(cond); }
    }

    // What screen readers are told the window is called. Chrome says "(Incognito)" there and not in the title. Asked through MSAA:
    // UI Automation gives the title for the window itself and has the name only on an element inside it.
    static string? NameOf(nint hwnd)
    {
        var iid = new Guid("618736e0-3c3d-11cf-810c-00aa00389b71"); // IAccessible
        nint window;
        if (AccessibleObjectFromWindow(hwnd, 0xFFFFFFFC, &iid, &window) < 0 || window == 0) return null; // OBJID_CLIENT
        var name = new VARIANT { vt = VT_BSTR }; // holds the text, so VariantClear frees it
        try
        {
            var self = new VARIANT { vt = VT_I4 }; // CHILDID_SELF
            return ((delegate* unmanaged[Stdcall]<nint, VARIANT*, nint*, int>)Slot(window, 10))(window, &self, &name.a) == 0 && name.a != 0 ? new string((char*)name.a) : null; // get_accName
        }
        finally { VariantClear(&name); Release(window); }
    }

    [LibraryImport("oleacc.dll")] private static partial int AccessibleObjectFromWindow(nint hwnd, uint id, Guid* iid, nint* obj);

    static bool Read(nint el, out string? value, out bool focused)
    {
        value = null;
        focused = false;
        var v = new VARIANT();
        if (Property(el, UIA_ValueValuePropertyId, &v) < 0) return false; // gone
        if (v.vt == VT_BSTR && v.a != 0) value = new string((char*)v.a);
        VariantClear(&v);
        var f = new VARIANT();
        if (Property(el, UIA_HasKeyboardFocusPropertyId, &f) < 0) return false;
        focused = f.vt == VT_BOOL && (short)f.a != 0;
        VariantClear(&f);
        return true;
    }

    static int Property(nint el, int id, VARIANT* v) =>
        ((delegate* unmanaged[Stdcall]<nint, int, VARIANT*, int>)Slot(el, 10))(el, id, v); // GetCurrentPropertyValue

    static nint Slot(nint obj, int index) => (*(nint**)obj)[index];

    static void Release(nint obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj);
    }
}
