using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;

namespace Sundial.App;

// Small helpers shared by the dashboard and the popup.
public static class Ui
{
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

    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m" : "0m";
}

// Talks to the tray agent through its hidden window. null = agent not running.
public static partial class Agent
{
    const uint WM_APP = 0x8000, WM_TOGGLE_PAUSE = WM_APP + 2, WM_QUERY_PAUSE = WM_APP + 3, WM_QUIT_AGENT = WM_APP + 4;

    public static bool? IsPaused() => Send(WM_QUERY_PAUSE);
    public static bool? TogglePause() => Send(WM_TOGGLE_PAUSE);
    public static void Quit() => Send(WM_QUIT_AGENT);

    static bool? Send(uint msg)
    {
        var hwnd = FindWindowW("Sundial.Agent.Window", null);
        return hwnd == 0 ? null : SendMessageW(hwnd, msg, 0, 0) != 0;
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowW(string cls, string? title);
    [LibraryImport("user32.dll")] private static partial nint SendMessageW(nint hwnd, uint msg, nint w, nint l);
}
