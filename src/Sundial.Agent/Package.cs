using System.Runtime.InteropServices;

namespace Sundial;

// The Microsoft Store version runs as a Windows package (see setup/store). Windows then hides from other programs what it creates
// under %LOCALAPPDATA% and what it writes to the registry, and the Store allows nothing that needs admin permission. So there Sundial
// keeps its data in the package's own folder under its real path, leaves startup switches to Windows Settings, and never asks for admin.
public static unsafe partial class Package
{
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    // A program started by a packaged app (an AI app running Sundial --mcp) counts as part of that app's package, so being in one isn't enough: it must be ours.
    public static readonly bool IsStore = Owns(Read(&GetCurrentPackagePath), AppContext.BaseDirectory);
    public static readonly string DataDir = DataDirOf(IsStore ? Read(&GetCurrentPackageFamilyName) : null);
    public static string Alias => Path.Combine(Local, @"Microsoft\WindowsApps\Sundial.exe"); // opens the installed version, whose own folder changes with each update

    public static bool Owns(string? package, string dir) =>
        package != null && dir.TrimEnd('\\').Equals(package.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    public static string DataDirOf(string? family) =>
        family == null ? Path.Combine(Local, "Sundial") : Path.Combine(Local, "Packages", family, @"LocalCache\Local\Sundial");

    // What the Store version records or shares only after the user said yes ("websites", "ai"). The download does it until told not to.
    public static bool Allows(Dictionary<string, string> settings, string what) => settings.GetValueOrDefault(what) is { } said ? said == "1" : !IsStore;

    // First start of the Store version where the download was used before: its history comes along, and the old folder stays as it is.
    // It is copied beside the new folder and moved into place whole, so a copy that was cut short starts over next time. Never file by file
    // into place: inside the package Windows shows the new folder's files under the old path too, and a second try would copy them onto themselves.
    public static void BringHistory(string from, string to)
    {
        if (File.Exists(Path.Combine(to, "sundial.db")) || !File.Exists(Path.Combine(from, "sundial.db"))) return;
        var part = to + ".part";
        if (Directory.Exists(part)) Directory.Delete(part, true);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith("-shm")) continue; // SQLite makes its own
            var copy = Path.Combine(part, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        if (Directory.Exists(to)) Directory.Delete(to, true); // without a database: a theme or a log at most
        Directory.Move(part, to);
    }

    static string? Read(delegate*<uint*, char*, int> ask)
    {
        uint length = 1024;
        var text = stackalloc char[1024];
        return ask(&length, text) == 0 ? new string(text) : null; // not in a package: an error code
    }

    [LibraryImport("kernel32.dll")] private static partial int GetCurrentPackagePath(uint* length, char* path);
    [LibraryImport("kernel32.dll")] private static partial int GetCurrentPackageFamilyName(uint* length, char* name);
}
