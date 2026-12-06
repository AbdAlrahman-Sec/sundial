using Microsoft.Win32;

namespace Sundial.Agent;

// Cheap reads for the security and disk alerts: a few registry keys and the drive list, no WMI, no extra thread.
static class Watch
{
    // Programs set to start with Windows, keyed by where they are listed and their name.
    public static Dictionary<string, string> StartupEntries()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Run(RegistryKey root, string path, string where)
        {
            using var k = root.OpenSubKey(path);
            if (k == null) return;
            foreach (var name in k.GetValueNames())
                if (name != "") found[$"{where}\\{name}"] = k.GetValue(name)?.ToString() ?? "";
        }
        Run(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU Run");
        Run(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "HKLM Run");
        Run(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "HKLM Run32");
        foreach (var folder in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) })
            if (Directory.Exists(folder))
                foreach (var f in Directory.EnumerateFiles(folder))
                    if (!f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)) found["Startup folder\\" + Path.GetFileName(f)] = f;
        return found;
    }

    // Apps using the camera or microphone right now, from what Windows records for its privacy settings:
    // a start time with no stop time. A desktop app also has to be running, in case it crashed mid-call.
    public static List<(string Device, string App)> DevicesInUse(ICollection<string> runningExes)
    {
        var list = new List<(string, string)>();
        foreach (var device in new[] { "webcam", "microphone" })
        {
            using var root = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{device}");
            if (root == null) continue;
            void Scan(RegistryKey parent, bool desktop)
            {
                foreach (var name in parent.GetSubKeyNames())
                {
                    if (name == "NonPackaged") continue;
                    using var k = parent.OpenSubKey(name);
                    if (k?.GetValue("LastUsedTimeStart") is not long start || start == 0 || k.GetValue("LastUsedTimeStop") is not long stop || stop != 0) continue;
                    if (desktop && !runningExes.Contains(Path.GetFileName(name.Replace('#', '\\')))) continue;
                    list.Add((device, WatchRule.AppName(name)));
                }
            }
            Scan(root, false);
            using (var np = root.OpenSubKey("NonPackaged")) if (np != null) Scan(np, true);
        }
        return list;
    }

    // Whether others can connect with Remote Desktop: the same switch as Settings, System, Remote Desktop.
    public static bool RemoteDesktopOn()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server");
        return k?.GetValue("fDenyTSConnections") is int deny && deny == 0;
    }

    // Antivirus and firewall health as Windows Security sees it, so another antivirus in place of Defender counts too.
    public static IEnumerable<(string Provider, int Health)> Protection()
    {
        foreach (var (name, flag) in new[] { ("antivirus", Native.WSC_ANTIVIRUS), ("firewall", Native.WSC_FIREWALL) })
            if (Native.WscGetSecurityProviderHealth(flag, out var health) == 0) yield return (name, health);
    }

    // Windows Update or a servicing step that needs a restart to finish.
    public static bool UpdateRestartPending()
    {
        foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
                                     @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending" })
            using (var k = Registry.LocalMachine.OpenSubKey(path)) if (k != null) return true;
        return false;
    }

    public static IEnumerable<(string Drive, long Free, long Total)> Drives()
    {
        foreach (var d in DriveInfo.GetDrives())
        {
            if (d.DriveType != DriveType.Fixed) continue;
            long free, total;
            try { if (!d.IsReady) continue; free = d.AvailableFreeSpace; total = d.TotalSize; }
            catch (IOException) { continue; }
            yield return (d.Name, free, total);
        }
    }
}
