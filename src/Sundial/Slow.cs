using System.Diagnostics;
using System.Runtime.InteropServices;
using Sundial.Agent;

namespace Sundial.App;

// Cpu and Gpu are shares of the whole processor and graphics card, Mem is bytes, Io is bytes read and written a second.
public sealed record SlowApp(string Name, string Exe, bool IsWindows, double Cpu, double Mem, double Io, double Gpu);
// Shares are 0..1, memory in GB, disk space in bytes. Speed: the processor's against its rated one. Null: this PC doesn't tell.
public sealed record SlowCheck(double Cpu, double? Speed, double MemUsed, double MemTotal, double? DiskBusy, double? Gpu,
    List<SlowApp> Apps, List<SlowApp> Hung, double? CpuTemp, double? GpuTemp, bool Saver, long SysFree, long SysTotal, TimeSpan Up);
public sealed record SlowFinding(string Level, string Title, string Detail, SlowApp? App = null); // App: quitting it would help

// "Why is my PC slow?" on the System page. Nothing here runs until the user clicks.
public static partial class Slow
{
    const int Seconds = 8;

    // Windows' own upkeep. It ends by itself, so waiting is the advice, not quitting.
    static readonly Dictionary<string, string> Upkeep = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MsMpEng.exe"] = "Windows Security is scanning your files", ["TiWorker.exe"] = "Windows is installing updates",
        ["TrustedInstaller.exe"] = "Windows is installing updates", ["SearchIndexer.exe"] = "Windows is indexing your files for search",
        ["CompatTelRunner.exe"] = "Windows is checking this PC for its next update",
    };

    public static Task<SlowCheck> RunAsync() => Task.Run(async () =>
    {
        using var sys = new SystemStats();
        using var idle = new Pdh(@"\PhysicalDisk(*)\% Idle Time");
        using var speed = new Pdh(@"\Processor Information(_Total)\% Processor Performance");
        var programs = new ProcessSampler();
        programs.Sample(DateTime.UtcNow);
        // Every reading below is the average since these first ones.
        await Task.Delay(TimeSpan.FromSeconds(Seconds));

        double cpu = sys.Cpu();
        var byPid = new Dictionary<int, double>();
        var gpu = sys.Gpu(byPid);
        var (used, total) = sys.Memory();
        var sampled = programs.Sample(DateTime.UtcNow);
        var gpuByName = byPid.Where(p => programs.Names.ContainsKey(p.Key)).GroupBy(p => programs.Names[p.Key], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(p => p.Value), StringComparer.OrdinalIgnoreCase);
        // Names as the rest of the page shows them; a program first seen just now goes by its file name.
        var known = Data.Programs(DateTime.Today.AddDays(-6), DateTime.Today.AddDays(1)).Programs
            .GroupBy(p => p.Exe, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var apps = sampled.Select(s => new SlowApp(known.GetValueOrDefault(s.Name)?.Name ?? Path.GetFileNameWithoutExtension(s.Name), s.Name,
            Upkeep.ContainsKey(s.Name) || (known.GetValueOrDefault(s.Name)?.IsWindows ?? false),
            s.Cpu, s.Mem, programs.IoRate.GetValueOrDefault(s.Name), gpuByName.GetValueOrDefault(s.Name))).ToList();
        var hung = Frozen();

        var disks = idle.Values().Where(v => v.Name != "_Total").Select(v => Math.Clamp(1 - v.Value / 100, 0, 1)).ToList();
        var temps = Data.Temps(DateTime.Now.AddMinutes(-2), DateTime.Now); // what the agent read last
        double? Hottest(string kind) => temps.Where(t => t.Kind == kind).Select(t => (double?)t.Latest).Max();
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        return new SlowCheck(cpu, speed.Values() is [var p, ..] ? p.Value / 100 : null, used, total, disks.Count > 0 ? disks.Max() : null, gpu,
            apps, apps.Where(a => hung.Contains(Path.GetFileNameWithoutExtension(a.Exe))).ToList(), Hottest("cpu"), Hottest("gpu"),
            GetSystemPowerStatus(out var power) != 0 && power.Saver == 1, drive.AvailableFreeSpace, drive.TotalSize, TimeSpan.FromMilliseconds(Environment.TickCount64));
    });

    // What the readings mean, the one you'd feel most first. Pure, so it is easy to test.
    public static (string Verdict, List<SlowFinding> Findings) Judge(SlowCheck c)
    {
        var f = new List<SlowFinding>();
        static string P(double v) => $"{v * 100:0}%";
        static string Gb(double bytes) => bytes >= 1L << 30 ? $"{bytes / (1L << 30):0.0} GB" : $"{bytes / (1 << 20):0} MB";
        SlowApp? Top(Func<SlowApp, double> by, double least) => c.Apps.MaxBy(by) is { } a && by(a) >= least ? a : null;
        // Who is behind it, and what to do about them.
        static string Blame(SlowApp? a, string doing) => a == null ? "No single program stands out: it's many small ones together."
            : Upkeep.TryGetValue(a.Exe, out var what) ? $"{what}. It stops by itself when it's done."
            : a.IsWindows ? $"{a.Name}, a part of Windows, {doing}. If it stays like this, restart your PC."
            : $"{a.Name} {doing}. Quitting it should help right away.";

        foreach (var a in c.Hung)
            f.Add(new("warn", $"{a.Name} isn't responding", "It has stopped answering Windows. Give it a minute: if it doesn't come back, quit it. Anything unsaved in it may be lost.", a));

        if (c.MemTotal > 0 && c.MemUsed / c.MemTotal >= 0.9)
        {
            var big = c.Apps.Where(a => !a.IsWindows).OrderByDescending(a => a.Mem).Take(3).Where(a => a.Mem >= 200 << 20).ToList();
            f.Add(new("warn", "Your memory is almost full", $"{c.MemUsed:0.0} of {c.MemTotal:0} GB is in use, so Windows keeps moving data to the disk, which is much slower. "
                + (big.Count > 0 ? $"Using the most: {string.Join(", ", big.Select(a => $"{a.Name} ({Gb(a.Mem)})"))}. Close what you don't need." : "Close what you don't need."), big.FirstOrDefault()));
        }

        if (c.DiskBusy >= 0.8)
        {
            var a = Top(x => x.Io, 5 << 20);
            f.Add(new("warn", "Your disk can't keep up", $"It was busy {P(c.DiskBusy.Value)} of the time, so opening apps and files has to wait. "
                + Blame(a, $"is reading and writing {Gb(a?.Io ?? 0)} a second"), a));
        }

        // Under load it should run at full speed; when idle, slowing down is normal.
        if (c.Speed < 0.7 && c.Cpu >= 0.5)
            f.Add(new("warn", "Your processor is running below its normal speed", $"It ran at {P(c.Speed.Value)} of its rated speed with plenty to do. Heat, a power-saving mode or a weak charger are the usual causes."));
        if (c.Cpu >= 0.8)
        {
            var a = Top(x => x.Cpu, 0.2);
            f.Add(new("warn", "Your processor is working flat out", $"It was {P(c.Cpu)} busy. " + Blame(a, $"is using {P(a?.Cpu ?? 0)} of it"), a));
        }

        if (c.CpuTemp >= 90 || c.GpuTemp >= 85)
            f.Add(new("warn", "Your PC is running hot", (c.CpuTemp >= 90 ? $"The processor is at {c.CpuTemp:0}°. " : "") + (c.GpuTemp >= 85 ? $"The graphics card is at {c.GpuTemp:0}°. " : "")
                + "Parts slow themselves down to cool off. Check that the fans and vents are clean and not covered."));
        if (c.Gpu >= 0.9)
        {
            var a = Top(x => x.Gpu, 0.2);
            f.Add(new("limit", "Your graphics card is working flat out", $"It was {P(c.Gpu.Value)} busy" + (a != null ? $", most of it for {a.Name}" : "")
                + ". That's normal in a game: lower its graphics settings if it stutters. Outside of games, quit what is using it.", a));
        }
        if (c.Saver) f.Add(new("limit", "Battery saver is on", "Windows holds the processor back to save power. Plug in, or turn battery saver off, for full speed."));
        if (c.SysTotal > 0 && c.SysFree < Math.Min(c.SysTotal * 0.1, 20L << 30))
            f.Add(new("warn", "Your Windows drive is almost full", $"{Gb(c.SysFree)} is free. Windows needs room to work, so empty the Recycle Bin and remove what you don't use."));

        var verdict = f.Count > 0 ? f[0].Title : "Nothing is slowing your PC down right now";
        if (f.Count == 0) f.Add(new("ok", "Everything has room to spare", "The processor, memory, disk and graphics card all kept up. If only websites are slow, check your connection on the Network page."));
        if (c.Up.TotalDays >= 14)
            f.Add(new("note", $"It has been {(int)c.Up.TotalDays} days since a restart", "A restart clears out what builds up over time. Choose Restart: Shut down may not clear everything."));
        return (verdict, f);
    }

    // Programs with a window that has stopped answering, by process name. dwm only shows the faded stand-in for one,
    // and a cloaked window is a Store app Windows has put to sleep, which is no fault.
    static unsafe HashSet<string> Frozen()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
            using (p)
                try
                {
                    int cloaked = 0;
                    if (p.MainWindowHandle is var w && w != 0 && IsHungAppWindow(w) != 0 && !p.ProcessName.Equals("dwm", StringComparison.OrdinalIgnoreCase)
                        && (DwmGetWindowAttribute(w, 14, &cloaked, 4) != 0 || cloaked == 0)) names.Add(p.ProcessName);
                }
                catch (InvalidOperationException) { } // it just ended
        return names;
    }

    [StructLayout(LayoutKind.Sequential)] struct PowerStatus { public byte Ac, Battery, Percent, Saver; public int Left, Full; }
    [LibraryImport("kernel32.dll")] private static partial int GetSystemPowerStatus(out PowerStatus s);
    [LibraryImport("user32.dll")] private static partial int IsHungAppWindow(nint window);
    [LibraryImport("dwmapi.dll")] private static unsafe partial int DwmGetWindowAttribute(nint window, int what, int* value, int size);
}
