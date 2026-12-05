using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;

namespace Sundial.App;

internal static partial class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();

        // One dashboard at a time: a second launch (e.g. tray click) brings the open one forward.
        using var single = new Mutex(true, @"Local\Sundial.App", out bool first);
        if (!first)
        {
            var me = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName("Sundial"))
                using (p)
                    if (p.Id != me && p.MainWindowHandle != 0)
                    {
                        ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
                        SetForegroundWindow(p.MainWindowHandle);
                    }
            return 0;
        }

        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    [LibraryImport("user32.dll")] private static partial int ShowWindow(nint hwnd, int cmd);
    [LibraryImport("user32.dll")] private static partial int SetForegroundWindow(nint hwnd);
}

internal static class SelfTest
{
    public static int Run()
    {
        var day = new DateTime(2026, 3, 10);
        var h = new double[24];
        var added = Data.AddToHours(day.AddHours(9.5), day.AddHours(11.25), day, h);
        var ok = h[9] == 30 && h[10] == 60 && h[11] == 15 && added == 105;

        Array.Clear(h);
        added = Data.AddToHours(day.AddHours(-1), day.AddHours(0.5), day, h); // started the evening before
        ok &= h[0] == 30 && added == 30;

        Array.Clear(h);
        ok &= Data.AddToHours(day.AddHours(23.5), day.AddHours(25), day, h) == 30 && h[23] == 30; // runs past midnight

        Console.WriteLine(ok ? "selftest ok" : "selftest FAILED");
        return ok ? 0 : 1;
    }
}
