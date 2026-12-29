using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Sundial.Agent;

// A real Windows notification through the WinRT toast API, called through raw COM vtables (no WinRT projection DLLs).
// Unlike a tray balloon it is kept in the notification center and waits there during Do not disturb.
internal static unsafe partial class Toast
{
    const string AppId = "Sundial";
    static nint _notifier;

    static readonly Guid ManagerStatics = new("50ac103f-d235-4598-bbef-98fe4d1a3ad4"), // IToastNotificationManagerStatics
        NotificationFactory = new("04124b20-82c6-4229-b109-fd9ed4662b53"), // IToastNotificationFactory
        XmlDocumentIO = new("6cd0e74e-ee65-4489-9ebf-ca43e87ba637"),
        XmlDocument = new("f7f3a506-1e87-42d6-bcfb-b8c809fa5494"),
        Notification2 = new("9dfb9fd1-143a-490e-90bf-b9fba7132de7"); // IToastNotification2

    // quiet: straight to the notification center, no pop-up. False if Windows refused; the caller then falls back to a tray balloon.
    public static bool Show(string title, string detail, bool quiet = false, bool sound = true)
    {
        var refs = new List<nint>();
        try
        {
            if (_notifier == 0)
            {
                CoInitializeEx(0, 0); // fails harmlessly if this thread is already initialized
                var statics = Track(refs, Factory("Windows.UI.Notifications.ToastNotificationManager", ManagerStatics));
                nint notifier;
                if (Package.IsStore) Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(statics, 6))(statics, &notifier)); // CreateToastNotifier: name, icon and link are the package's
                else
                {
                    Register();
                    var id = Str(AppId);
                    try { Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(statics, 7))(statics, id, &notifier)); } // CreateToastNotifierWithId
                    finally { WindowsDeleteString(id); }
                }
                _notifier = notifier;
            }

            var cls = Str("Windows.Data.Xml.Dom.XmlDocument");
            nint inst;
            try { Check(RoActivateInstance(cls, &inst)); } finally { WindowsDeleteString(cls); }
            Track(refs, inst);
            var io = Track(refs, Query(inst, XmlDocumentIO));
            var xml = Str($"""<toast activationType="protocol" launch="sundial:"><visual><binding template="ToastGeneric"><text>{Esc(title)}</text><text>{Esc(detail)}</text></binding></visual>{(sound ? "" : "<audio silent=\"true\"/>")}</toast>""");
            try { Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(io, 6))(io, xml)); } finally { WindowsDeleteString(xml); } // LoadXml
            var doc = Track(refs, Query(inst, XmlDocument));

            var factory = Track(refs, Factory("Windows.UI.Notifications.ToastNotification", NotificationFactory));
            nint toast;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(factory, 6))(factory, doc, &toast)); // CreateToastNotification
            Track(refs, toast);
            if (quiet)
            {
                var t2 = Track(refs, Query(toast, Notification2));
                Check(((delegate* unmanaged[Stdcall]<nint, byte, int>)Slot(t2, 10))(t2, 1)); // put_SuppressPopup
            }
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(_notifier, 6))(_notifier, toast)); // IToastNotifier.Show
            return true;
        }
        catch (Exception) { return false; }
        finally { foreach (var p in refs) Release(p); }
    }

    // Windows shows the name and icon of an unpackaged app's notifications from this key.
    // The sundial: link makes a click on the notification open the dashboard, like a click on the old balloon.
    static void Register()
    {
        var dir = AppContext.BaseDirectory;
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId))
        {
            k.SetValue("DisplayName", "Sundial");
            k.SetValue("IconUri", Path.Combine(dir, "sundial.ico"));
        }
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\sundial"))
        {
            k.SetValue("", "URL:Sundial");
            k.SetValue("URL Protocol", "");
        }
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\sundial\shell\open\command"))
            k.SetValue("", $"\"{Path.Combine(dir, "Sundial.exe")}\"");
    }

    static string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? "";
    static nint Track(List<nint> refs, nint p) { refs.Add(p); return p; }
    static nint Slot(nint obj, int i) => (*(nint**)obj)[i];
    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
    static void Release(nint p) { if (p != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(p, 2))(p); }

    static nint Query(nint obj, Guid iid)
    {
        nint r;
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, &iid, &r));
        return r;
    }

    static nint Factory(string cls, Guid iid)
    {
        nint h = Str(cls), f;
        try { Check(RoGetActivationFactory(h, &iid, &f)); } finally { WindowsDeleteString(h); }
        return f;
    }

    static nint Str(string s)
    {
        nint h;
        fixed (char* p = s) Check(WindowsCreateString(p, (uint)s.Length, &h));
        return h;
    }

    [LibraryImport("ole32.dll")] private static partial int CoInitializeEx(nint reserved, uint model);
    [LibraryImport("combase.dll")] private static partial int WindowsCreateString(char* s, uint length, nint* h);
    [LibraryImport("combase.dll")] private static partial int WindowsDeleteString(nint h);
    [LibraryImport("combase.dll")] private static partial int RoGetActivationFactory(nint classId, Guid* iid, nint* factory);
    [LibraryImport("combase.dll")] private static partial int RoActivateInstance(nint classId, nint* instance);
}
