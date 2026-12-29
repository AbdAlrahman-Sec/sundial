using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Win32;

namespace Sundial.App;

// Small helpers shared by the dashboard and the popup.
public static partial class Ui
{
    // Windows shows a new window before its first drawing is ready, filled with the user's accent colour. Kept invisible until then.
    public static void HideUntilDrawn(Window w)
    {
        if (w.TryGetPlatformHandle()?.Handle is not { } h) return;
        void Cloak(int on) => DwmSetWindowAttribute(h, 13, on, sizeof(int)); // DWMWA_CLOAK
        Cloak(1);
        w.Opened += (_, _) =>
        {
            w.RequestAnimationFrame(_ => w.RequestAnimationFrame(_ => DispatcherTimer.RunOnce(() => Cloak(0), TimeSpan.FromMilliseconds(30))));
            DispatcherTimer.RunOnce(() => Cloak(0), TimeSpan.FromSeconds(1)); // never stays invisible, whatever happens to the frames
        };
    }

    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, int size);

    static readonly Dictionary<string, Bitmap?> Icons = new();

    // App icon from the agent's cache; null means "show letters instead".
    public static Bitmap? Icon(string? file)
    {
        if (file == null) return null;
        if (!Icons.TryGetValue(file, out var bmp))
        {
            try { bmp = new Bitmap(Path.Combine(Data.IconDir, file)); }
            catch (Exception e) when (e is IOException or ArgumentException) { bmp = null; } // missing/corrupt
            Icons[file] = bmp;
        }
        return bmp;
    }

    public static string Mono(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var s = words.Length > 1 ? $"{words[0][0]}{words[1][0]}" : name.Length > 1 ? name[..2] : name;
        return s.Length > 1 ? char.ToUpperInvariant(s[0]) + s[1..] : s.ToUpperInvariant();
    }

    // Alert kinds the agent writes, with a label and a 16-px line icon.
    public static readonly (string Kind, string Label)[] Kinds = [("limit", "Limits"), ("rule", "Custom"), ("cpu", "CPU"), ("memory", "Memory"), ("leak", "Memory leak"), ("diskio", "Disk activity"), ("day", "Screen time"), ("temp", "Temperature"), ("review", "Weekly review"), ("focus", "Focus"), ("goal", "Goals"), ("disk", "Disk space"), ("restart", "Restart"), ("startup", "Startup"), ("privacy", "Camera & mic"), ("remote", "Remote access"), ("protection", "Protection")];

    public static Geometry KindIcon(string kind) => Geometry.Parse(kind switch
    {
        "limit" => "M4.5,2 L11.5,2 M4.5,14 L11.5,14 M5.5,2 L5.5,3.5 C5.5,5.5 10.5,6 10.5,8 C10.5,10 5.5,10.5 5.5,12.5 L5.5,14 M10.5,2 L10.5,3.5 C10.5,5.5 5.5,6 5.5,8 C5.5,10 10.5,10.5 10.5,12.5 L10.5,14",
        "cpu" or "driver" => "M4,4 H12 V12 H4 Z M6.5,6.5 H9.5 V9.5 H6.5 Z M6,1.5 V4 M10,1.5 V4 M6,12 V14.5 M10,12 V14.5 M1.5,6 H4 M1.5,10 H4 M12,6 H14.5 M12,10 H14.5",
        "memory" => "M2,5 H14 V11 H2 Z M4.5,11 V13.5 M8,11 V13.5 M11.5,11 V13.5 M5,7.5 V8.5 M8,7.5 V8.5 M11,7.5 V8.5",
        "day" or "screen" => "M8,2 A6,6 0 1 0 8.01,2 M8,5 L8,8 L10,9.5",
        "rule" => "M4,11 V7 A4,4 0 0 1 12,7 V11 L13,12 H3 Z M6.5,14 H9.5",
        "break" => "M3,6 H11 V10 A3,3 0 0 1 8,13 H6 A3,3 0 0 1 3,10 Z M11,7 H12 A1.5,1.5 0 0 1 12,10 H11 M5.5,2 V4 M8.5,2 V4",
        "temp" => "M6.5,2.5 A1.5,1.5 0 0 1 9.5,2.5 V9.2 A3,3 0 1 1 6.5,9.2 Z M8,6 V10.5",
        "goal" => "M4,14 V2.5 M4,3 H12 L10,6 L12,9 H4",
        "leak" => "M2,7 H14 V12 H2 Z M4.5,12 V14 M8,12 V14 M11.5,12 V14 M8,5.5 V1.5 M6,3.5 L8,1.5 L10,3.5",
        "restart" or "update" => "M13,8 A5,5 0 1 1 11.5,4.5 M12,1.8 V4.8 H9",
        "diskio" => "M2,9 H14 V13 H2 Z M11,11 L11.1,11 M5.5,6.5 V1.5 M3.8,3.2 L5.5,1.5 L7.2,3.2 M10.5,1.5 V6.5 M8.8,4.8 L10.5,6.5 L12.2,4.8",
        "disk" => "M2,9 H14 V13 H2 Z M2,9 L4,3 H12 L14,9 M11,11 L11.1,11",
        "startup" => "M8,2 V7.5 M4.6,4.6 A5,5 0 1 0 11.4,4.6",
        "remote" => "M2,3 H14 V11 H2 Z M5.5,14 H10.5 M8,11 V14 M6,7 H10 M8.5,5.5 L10,7 L8.5,8.5",
        "protection" => "M8,1.8 L13,3.8 V7.5 C13,10.8 10.8,13 8,14.2 C5.2,13 3,10.8 3,7.5 V3.8 Z M5.8,8 L7.3,9.5 L10.3,6.5",
        "privacy" => "M2,5 H11 V12 H2 Z M11,7.5 L14,5.5 V11.5 L11,9.5",
        "focus" => "M8,2 A6,6 0 1 0 8.01,2 M8,5 A3,3 0 1 0 8.01,5 M8,7.9 L8,8.1",
        "review" => "M2.5,13.5 H13.5 M4,13.5 V8.5 M7,13.5 V4.5 M10,13.5 V6.5 M13,13.5 V2.5",
        "install" => "M8,2 V10 M5,7 L8,10 L11,7 M3,13.5 H13",
        "remove" => "M3,4.5 H13 M6.5,4.5 V2.5 H9.5 V4.5 M4.5,4.5 L5.2,13.5 H10.8 L11.5,4.5",
        "windows" => "M2.5,2.5 H7 V7 H2.5 Z M9,2.5 H13.5 V7 H9 Z M2.5,9 H7 V13.5 H2.5 Z M9,9 H13.5 V13.5 H9 Z",
        "stop" => "M2,3 H14 V11 H2 Z M5.5,14 H10.5 M8,11 V14 M6.5,5.5 L9.5,8.5 M9.5,5.5 L6.5,8.5",
        "ram" => "M2,5 H14 V11 H2 Z M4.5,11 V13.5 M8,11 V13.5 M11.5,11 V13.5 M5,7.5 V8.5 M8,7.5 V8.5 M11,7.5 V8.5",
        _ => "M8,2.5 L14,13.5 L2,13.5 Z M8,6.5 L8,9.5 M8,11.5 L8,11.6",
    });

    // What a custom alert does, in words: (title, explanation). Mirrors RuleWatch in the agent.
    // The first day of the week from Windows' region settings (the app runs with invariant culture).
    public static DayOfWeek FirstDayOfWeek()
    {
        // iFirstDayOfWeek: 0 = Monday ... 6 = Sunday
        var v = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\International", "iFirstDayOfWeek", "0") as string;
        return int.TryParse(v, out var i) && i is >= 0 and <= 6 ? (DayOfWeek)((i + 1) % 7) : DayOfWeek.Monday;
    }

    // "every day", "Mon to Fri", "Sat, Sun": days as LimitPlan keeps them.
    public static string Days(int days) => days == LimitPlan.EveryDay ? "every day" : days == 62 ? "Mon to Fri"
        : string.Join(", ", Enumerable.Range(0, 7).Select(i => (DayOfWeek)(((int)FirstDayOfWeek() + i) % 7)).Where(d => LimitPlan.Has(days, d)).Select(d => d.ToString()[..3]));

    public static string DayName(DateTime d) =>
        d == DateTime.Today ? "Today" : d == DateTime.Today.AddDays(-1) ? "Yesterday" : d.ToString("dddd, d MMMM");

    public static string Ago(DateTime t)
    {
        var span = DateTime.Now - t;
        return span.TotalMinutes < 2 ? "just now" : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min ago"
            : t.Date == DateTime.Today ? $"today {t:HH:mm}" : t.Date == DateTime.Today.AddDays(-1) ? $"yesterday {t:HH:mm}"
            : t.Year == DateTime.Today.Year ? t.ToString("d MMM") : t.ToString("d MMM yyyy");
    }

    // "4h", "1h 30m", "45m": for settings values rather than measured time.
    public static string Short(int minutes) =>
        minutes < 60 ? $"{minutes}m" : minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes / 60}h {minutes % 60}m";

    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m" : t > TimeSpan.Zero ? "<1m" : "0m";
}

// Talks to the tray agent through its hidden window. null = agent not running.
public static partial class Agent
{
    const uint WM_APP = 0x8000, WM_TOGGLE_PAUSE = WM_APP + 2, WM_QUERY_PAUSE = WM_APP + 3, WM_QUIT_AGENT = WM_APP + 4, WM_RELOAD = WM_APP + 6;

    public static bool? IsPaused() => Send(WM_QUERY_PAUSE);
    public static bool? TogglePause() => Send(WM_TOGGLE_PAUSE);
    public static void Quit() => Send(WM_QUIT_AGENT);
    public static void Reload() => Send(WM_RELOAD); // re-read settings now (the agent also does once a minute)

    // For the Store version: is the download here too, running or set to start at sign-in? They share names, so only one of them can record.
    public static bool DownloadToo()
    {
        try
        {
            var hwnd = FindWindowW("Sundial.Agent.Window", null);
            if (hwnd != 0 && GetWindowThreadProcessId(hwnd, out var pid) != 0)
                using (var p = System.Diagnostics.Process.GetProcessById((int)pid))
                    if (p.MainModule?.FileName is { } exe && !exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { } // it just ended
        using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SettingsPage.RunKey);
        return run?.GetValue("Sundial") is string start && File.Exists(start.Trim('"'));
    }

    static bool? Send(uint msg)
    {
        var hwnd = FindWindowW("Sundial.Agent.Window", null);
        return hwnd == 0 ? null : SendMessageW(hwnd, msg, 0, 0) != 0;
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowW(string cls, string? title);
    [LibraryImport("user32.dll")] private static partial nint SendMessageW(nint hwnd, uint msg, nint w, nint l);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
