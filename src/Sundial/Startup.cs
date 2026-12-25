using System.Diagnostics;
using Microsoft.Win32;

namespace Sundial.App;

// Key: its name in the list it is in. Everyone: listed for every user of this PC, which only an administrator can change.
public sealed record StartupEntry(string Key, string Command, string List, bool Everyone, bool On)
{
    public string? Exe => Startup.Exe(Command);
}

// Programs that open with Windows. Turning one off sets the same mark as Task Manager's Startup tab, so nothing is removed and either can turn it back on.
public static class Startup
{
    const string Windows = @"Software\Microsoft\Windows\CurrentVersion\", Approved = Windows + @"Explorer\StartupApproved\";

    public static List<StartupEntry> Read()
    {
        var found = new List<StartupEntry>();
        void Add(string key, string command, string list, bool everyone)
        {
            using var marks = (everyone ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(Approved + list);
            found.Add(new(key, command, list, everyone, IsOn(marks?.GetValue(key) as byte[])));
        }
        void Run(RegistryKey root, string path, string list)
        {
            using var k = root.OpenSubKey(path);
            foreach (var name in k?.GetValueNames() ?? [])
                if (name != "" && k!.GetValue(name)?.ToString() is { Length: > 0 } command) Add(name, command, list, root == Registry.LocalMachine);
        }
        Run(Registry.CurrentUser, Windows + "Run", "Run");
        Run(Registry.LocalMachine, Windows + "Run", "Run");
        Run(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32");
        foreach (var (folder, everyone) in new[] { (Environment.SpecialFolder.Startup, false), (Environment.SpecialFolder.CommonStartup, true) })
            if (Environment.GetFolderPath(folder) is { Length: > 0 } dir && Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir))
                    if (!f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)) Add(Path.GetFileName(f), f, "StartupFolder", everyone);
        return found;
    }

    public static void Set(StartupEntry e, bool on)
    {
        if (e.Everyone) throw new InvalidOperationException("Only an administrator can change this one.");
        using var k = Registry.CurrentUser.CreateSubKey(Approved + e.List);
        k.SetValue(e.Key, Mark(on, DateTime.UtcNow), RegistryValueKind.Binary);
    }

    // Windows' mark: 12 bytes, an odd first one means off, followed by when it was turned off. No mark means on.
    public static bool IsOn(byte[]? mark) => mark is not [var first, ..] || (first & 1) == 0;
    public static byte[] Mark(bool on, DateTime now) => on ? [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0] : [3, 0, 0, 0, .. BitConverter.GetBytes(now.ToFileTimeUtc())];

    // The program a startup command opens: a quoted path, or everything up to the first .exe; null when it has none.
    public static string? Exe(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command).Trim();
        if (command.StartsWith('"')) return command.IndexOf('"', 1) is > 1 and var close ? command[1..close] : null;
        return command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) is > 0 and var end ? command[..(end + 4)] : null;
    }

    // What to call it and who made it. A launcher's own name says nothing ("Update"), so there the entry's name is used.
    public static (string Name, string Maker) Describe(StartupEntry e)
    {
        var own = e.List == "StartupFolder" ? Path.GetFileNameWithoutExtension(e.Key) : e.Key;
        if (e.Exe is not { } exe || !File.Exists(exe)) return (own, "");
        var v = FileVersionInfo.GetVersionInfo(exe);
        bool launcher = Path.GetFileName(exe).ToLowerInvariant() is "update.exe" or "rundll32.exe" or "cmd.exe" or "powershell.exe" or "wscript.exe";
        return (e.List == "StartupFolder" || launcher || string.IsNullOrWhiteSpace(v.FileDescription) ? own : v.FileDescription.Trim(), v.CompanyName?.Trim() ?? "");
    }
}
