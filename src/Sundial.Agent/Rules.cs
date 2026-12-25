namespace Sundial.Agent;

public readonly record struct Baseline(double Mem, long Samples);
public readonly record struct Alert(string Kind, string Title, string Detail);

// Daily app limits: which notification is due. Pure, so it is easy to test.
public static class LimitRule
{
    public static readonly TimeSpan RepeatEvery = TimeSpan.FromMinutes(30);

    // 0 = nothing, 1 = a few minutes left (Thresholds.LimitWarn), 2 = limit reached, 3+ = still going (every 30 min over).
    public static int Stage(TimeSpan used, TimeSpan limit)
    {
        if (used >= limit) return 2 + (int)((used - limit) / RepeatEvery);
        var warn = Thresholds.Current.LimitWarn;
        if (limit >= warn * 3 && limit - used <= warn) return 1; // no warning on a limit barely longer than it
        return 0;
    }

    public static Alert Message(int stage, string app, TimeSpan used, TimeSpan limit) => stage switch
    {
        1 => new("limit", $"{Fmt(limit - used)} left on {app}", $"You've used {Fmt(used)} of your {Fmt(limit)} daily limit."),
        2 => new("limit", $"{app} reached its daily limit", $"{Fmt(used)} used today."),
        _ => new("limit", $"Still on {app}", $"{Fmt(used)} today, {Fmt(used - limit)} over your {Fmt(limit)} limit."),
    };

    // A limit set to block: once its time is up, the app is kept out of the front for the rest of the day.
    // Never the shell or Windows itself, so blocking can't take the taskbar or desktop away.
    public static bool ShouldBlock(TimeSpan used, TimeSpan limit, bool block, string path) =>
        block && used >= limit && !path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\", StringComparison.OrdinalIgnoreCase);

    // until: the block is for set hours and ends then. null: the daily time is used up.
    public static Alert BlockSoon(string app, TimeSpan grace, DateTime? until = null) =>
        new("limit", $"{app} will be blocked in {Fmt(grace)}", $"{(until is { } u ? $"You blocked it until {u:HH:mm}" : "Your time is up for today")}. Save your work, or open Blocks in Sundial for 15 more minutes.");

    public static Alert BlockedHours(string app, DateTime until) =>
        new("limit", $"{app} is blocked until {until:HH:mm}", "You set these hours. For more time, open Blocks in Sundial.");

    public static Alert Blocked(string app, TimeSpan limit) =>
        new("limit", $"{app} is blocked for today", $"You've used your {Fmt(limit)} limit. For more time, open Blocks in Sundial.");

    // The stages already notified today, kept in a setting so restarting the agent doesn't repeat them.
    // One line for the date, then "app<TAB>stage" per line.
    public static string SaveStages(DateTime day, IReadOnlyDictionary<string, int> stages) =>
        string.Join("\n", stages.Select(kv => $"{kv.Key}\t{kv.Value}").Prepend(day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));

    public static Dictionary<string, int> LoadStages(string? text, DateTime today)
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lines = (text ?? "").Split('\n');
        if (lines[0] != today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) return d; // another day: start over
        foreach (var l in lines.Skip(1))
            if (l.Split('\t') is [var app, var s] && int.TryParse(s, out var n)) d[app] = n;
        return d;
    }

    public static string Fmt(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{Math.Max(1, (int)Math.Round(t.TotalMinutes))}m";
}

// A warning before a block: when an app's time runs out, it gets a grace period to save work, then it's blocked.
// The grace starts over whenever blocking stops applying (unblocked for a while, limit raised, switch off).
// Focus sessions: the chosen apps are minimized until the session ends.
public static class FocusRule
{
    public static Alert Done(TimeSpan length, int blocked) => new("focus", "Focus session done",
        $"{LimitRule.Fmt(length)} focused. " + (blocked == 0 ? "Nothing got in the way." : $"Sundial kept {blocked} distraction{(blocked == 1 ? "" : "s")} away."));

    public static Alert Blocked(string app, TimeSpan left) =>
        new("focus", $"{app} is blocked while you focus", $"{LimitRule.Fmt(left)} left in this session.");
}

public sealed class BlockGrace
{
    public static readonly TimeSpan Length = TimeSpan.FromMinutes(2);
    readonly Dictionary<string, DateTime> _until = new(StringComparer.OrdinalIgnoreCase);

    // Warn: the grace just started (show the warning). Block: the grace is over.
    public (bool Warn, bool Block) Step(string app, bool shouldBlock, DateTime now)
    {
        if (!shouldBlock) { _until.Remove(app); return (false, false); }
        if (!_until.TryGetValue(app, out var until)) { _until[app] = now + Length; return (true, false); }
        return (false, now >= until);
    }
}

// When each alert fires: the numbers from the Alerts settings page (AlertConfig), as the rules use them.
public sealed record Thresholds(double CpuBusy, TimeSpan CpuWindow, double MemFactor, long MemFloor, TimeSpan DayExtra, double DayShare, double MemLow,
    double DiskIoRate, TimeSpan DiskIoWindow, long LeakGrowth, double CpuTemp, double GpuTemp, double DriveTemp,
    double DiskFreeShare, long DiskFreeFloor, int RestartDays, TimeSpan LimitWarn)
{
    public static Thresholds From(IReadOnlyDictionary<string, string> s)
    {
        double V(string key) => AlertConfig.Value(s, key);
        TimeSpan Min(string key) => TimeSpan.FromMinutes(V(key));
        long Mb(string key) => (long)(V(key) * (1 << 20));
        return new(V("cpu.percent") / 100, Min("cpu.minutes"), V("memory.times"), Mb("memory.mb"), Min("day.minutes"), V("day.percent") / 100,
            V("memory.full") / 100, V("diskio.mbps") * (1 << 20), Min("diskio.minutes"), Mb("leak.mb"),
            V("temp.cpu"), V("temp.gpu"), V("temp.drive"), V("disk.percent") / 100, Mb("disk.gb") << 10, (int)V("restart.days"), Min("limit.warn"));
    }

    public static Thresholds For(string? level) => From(new Dictionary<string, string> { ["sensitivity"] = level ?? "normal" });
    public static readonly Thresholds Low = For("low"), Normal = For("normal"), High = For("high");
    public static Thresholds Current { get; set; } = Normal; // set from settings by the agent, read by the rules below
}

// Watches per-program CPU and memory (summed over all processes with the same name) for things worth a heads-up:
//  - a background program holding a lot of CPU for 10 minutes (stuck process, miner, runaway updater)
//  - a program using far more memory than it usually does (leak)
//  - the PC running low on memory, with the programs holding the most
public sealed class ResourceWatch
{
    // Windows' own memory parts: they grow when memory is tight, but the user can't close them, so they're never "the problem".
    static readonly HashSet<string> System = new(StringComparer.OrdinalIgnoreCase) { "Memory Compression", "System", "Registry", "Secure System" };
    static readonly TimeSpan LowSustain = TimeSpan.FromMinutes(5), LowQuiet = TimeSpan.FromHours(2);
    DateTime? _lowSince;
    DateTime _lowAlerted = DateTime.MinValue;

    public Thresholds Limits { get; set; } = Thresholds.Normal; // CpuBusy is a share of the whole machine, all cores
    public const long MinSamples = 120;        // ~1 hour of observation before judging memory
    static readonly TimeSpan CpuQuiet = TimeSpan.FromHours(3), MemQuiet = TimeSpan.FromHours(6);

    sealed class State
    {
        public DateTime? BusySince;
        public double BusyCpuSum; public int BusyCount;
        public DateTime CpuAlerted = DateTime.MinValue, MemAlerted = DateTime.MinValue;
    }

    readonly Dictionary<string, State> _state = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Baseline> Baselines { get; }

    public ResourceWatch(Dictionary<string, Baseline> baselines) => Baselines = baselines;

    // cpu: share of the whole machine since the previous sample. foreground: exe name of the app in front (exempt from CPU alerts).
    // memory: share of RAM in use (0..1) and total GB, when known.
    public List<Alert> Sample(IEnumerable<(string Name, double Cpu, long Mem)> programs, DateTime now, string? foreground, (double Load, double TotalGb)? memory = null)
    {
        var alerts = new List<Alert>();
        var list = programs.ToList();
        if (memory is { } m && LowMemory(list, now, m.Load, m.TotalGb) is { } low) alerts.Add(low);
        foreach (var (name, cpu, mem) in list)
        {
            if (System.Contains(name)) continue;
            var s = _state.TryGetValue(name, out var st) ? st : _state[name] = new State();

            // CPU: count only while the program is in the background; the app you are using may well be busy.
            bool busy = cpu >= Limits.CpuBusy && !string.Equals(name, foreground, StringComparison.OrdinalIgnoreCase);
            if (!busy) { s.BusySince = null; s.BusyCpuSum = 0; s.BusyCount = 0; }
            else
            {
                s.BusySince ??= now;
                s.BusyCpuSum += cpu; s.BusyCount++;
                if (now - s.BusySince >= Limits.CpuWindow && now - s.CpuAlerted >= CpuQuiet)
                {
                    s.CpuAlerted = now;
                    alerts.Add(new("cpu", $"{name} is busy in the background",
                        $"About {s.BusyCpuSum / s.BusyCount * 100:0}% CPU for the last {(int)(now - s.BusySince.Value).TotalMinutes} minutes."));
                }
            }

            // Memory: compare with this program's own long-run average, then fold the sample into it.
            var b = Baselines.GetValueOrDefault(name);
            if (b.Samples >= MinSamples && mem >= Limits.MemFloor && mem >= b.Mem * Limits.MemFactor && now - s.MemAlerted >= MemQuiet)
            {
                s.MemAlerted = now;
                alerts.Add(new("memory", $"{name} is using {mem / (double)(1L << 30):0.0} GB",
                    $"About {mem / b.Mem:0}× its usual memory."));
            }
            const double Alpha = 0.002; // slow average: a 30 s sample moves it ~0.2%, so a leak can't quickly become "usual"
            Baselines[name] = b.Samples == 0 ? new(mem, 1) : new(b.Mem + (mem - b.Mem) * Alpha, b.Samples + 1);
        }
        return alerts;
    }

    Alert? LowMemory(List<(string Name, double Cpu, long Mem)> programs, DateTime now, double load, double totalGb)
    {
        if (load < Limits.MemLow) { _lowSince = null; return null; }
        _lowSince ??= now;
        if (now - _lowSince < LowSustain || now - _lowAlerted < LowQuiet) return null;
        _lowAlerted = now;
        var top = programs.Where(p => !System.Contains(p.Name)).OrderByDescending(p => p.Mem).Take(3)
            .Select(p => $"{Path.GetFileNameWithoutExtension(p.Name)} {p.Mem / (double)(1L << 30):0.0} GB");
        return new("memory", "Memory is running low",
            $"{load * 100:0}% of {totalGb:0} GB in use. Using the most: {string.Join(", ", top)}. Closing one frees it up.");
    }
}

// A part running hot for 5 minutes (CPU 90°, GPU 85°, drive 70° by default). Then quiet for 2 hours for that sensor.
public sealed class TempWatch
{
    static readonly TimeSpan Sustain = TimeSpan.FromMinutes(5), Quiet = TimeSpan.FromHours(2);
    readonly Dictionary<string, DateTime> _hotSince = new(), _alerted = new();

    public static double? Limit(string kind) => kind switch
    {
        "cpu" => Thresholds.Current.CpuTemp, "gpu" => Thresholds.Current.GpuTemp, "drive" => Thresholds.Current.DriveTemp, _ => null,
    };

    public List<Alert> Sample(IEnumerable<(string Kind, string Sensor, double Celsius)> temps, DateTime now)
    {
        var alerts = new List<Alert>();
        foreach (var (kind, sensor, c) in temps)
        {
            if (Limit(kind) is not { } limit || c < limit) { _hotSince.Remove(sensor); continue; }
            var since = _hotSince.TryGetValue(sensor, out var s) ? s : _hotSince[sensor] = now;
            if (now - since < Sustain || (_alerted.TryGetValue(sensor, out var a) && now - a < Quiet)) continue;
            _alerted[sensor] = now;
            var part = kind switch { "cpu" => "CPU", "gpu" => "GPU", _ => "A drive" };
            alerts.Add(new("temp", $"{part} is running hot",
                $"{sensor} has been at {c:0}°C for {Sustain.TotalMinutes:0} minutes. Check the fans and airflow, or close what's working it hardest."));
        }
        return alerts;
    }
}

// The week in review, on the first day of a new week: last week's screen time against the week before.
public static class ReviewRule
{
    public static Alert? Message(TimeSpan last, TimeSpan before)
    {
        if (last < TimeSpan.FromHours(1)) return null; // nothing much to review (just installed, or away all week)
        var diff = last - before;
        var compare = before < TimeSpan.FromHours(1) ? ""
            : Math.Abs(diff.TotalMinutes) < 30 ? ", about the same as the week before"
            : $", {LimitRule.Fmt(diff.Duration())} {(diff < TimeSpan.Zero ? "less" : "more")} than the week before";
        return new("review", "Your week in review", $"{LimitRule.Fmt(last)} on the PC last week{compare}. Open Sundial to see what changed.");
    }
}

// Screen time well above the user's own average: once per day.
public static class DayRule
{
    public static bool IsHigh(TimeSpan today, TimeSpan? average, Thresholds? t = null)
    {
        t ??= Thresholds.Normal;
        return average is { } avg && avg > TimeSpan.FromMinutes(30) && today >= avg + Max(t.DayExtra, avg * t.DayShare);
    }

    static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}

// Alerts the user sets up on the Limits page. Kinds and values:
//   screen: total screen time today reaches `value` minutes (once a day)
//   break:  `value` minutes of use without a break (idle past the away timeout, lock or sleep); repeats every `value` minutes until one
//   cpu:    the whole CPU stays at or above `value` % for 5 minutes (then quiet for an hour)
//   ram:    memory in use stays at or above `value` % for 5 minutes (then quiet for an hour)
public sealed record Rule(long Id, string Kind, int Value);

public sealed class RuleWatch
{
    public static readonly TimeSpan Sustain = TimeSpan.FromMinutes(5), Quiet = TimeSpan.FromHours(1);

    readonly Dictionary<long, DateTime> _fired = new();     // last time each rule fired
    readonly Dictionary<long, DateTime> _highSince = new(); // cpu/ram rules: when the level was first reached

    // today: screen time so far. activeSince: start of the current stretch without a break (null while away/paused).
    // cpu, ram: 0..1 of the whole machine. top*: the program using the most, for the message.
    public List<Alert> Check(IEnumerable<Rule> rules, DateTime now, DateTime localToday, TimeSpan today, DateTime? activeSince,
        double cpu, string? topCpu, double ram, double usedGb, double totalGb, string? topMem)
    {
        var alerts = new List<Alert>();
        foreach (var r in rules)
        {
            var last = _fired.GetValueOrDefault(r.Id, DateTime.MinValue);
            Alert? a = null;
            switch (r.Kind)
            {
                case "screen":
                    var goal = TimeSpan.FromMinutes(r.Value);
                    if (today >= goal && last.ToLocalTime().Date != localToday)
                        a = new("rule", $"Screen time passed {LimitRule.Fmt(goal)}", $"{LimitRule.Fmt(today)} on the PC today.");
                    break;
                case "break":
                    var every = TimeSpan.FromMinutes(r.Value);
                    if (activeSince is { } since && now - (last > since ? last : since) >= every)
                        a = new("rule", "Time for a break", $"You've been at the PC for {LimitRule.Fmt(now - since)} without one.");
                    break;
                case "cpu":
                    if (Sustained(r, cpu * 100, now) && now - last >= Quiet)
                        a = new("rule", $"CPU above {r.Value}%", $"{cpu * 100:0}% for the last 5 minutes{(topCpu != null ? $". Busiest: {topCpu}" : "")}.");
                    break;
                case "ram":
                    if (Sustained(r, ram * 100, now) && now - last >= Quiet)
                        a = new("rule", $"Memory above {r.Value}%", $"{usedGb:0.0} of {totalGb:0} GB in use for 5 minutes{(topMem != null ? $". Largest: {topMem}" : "")}.");
                    break;
            }
            if (a is { } fired) { _fired[r.Id] = now; alerts.Add(fired); }
        }
        return alerts;
    }

    bool Sustained(Rule r, double level, DateTime now)
    {
        if (level < r.Value) { _highSince.Remove(r.Id); return false; }
        if (!_highSince.TryGetValue(r.Id, out var since)) _highSince[r.Id] = since = now;
        return now - since >= Sustain;
    }
}

public sealed record BenchFinding(string Level, string Title, string Detail); // Level: "limit", "warn", "note" or "ok"

// What a Test-tab run means: which part held the program back, whether memory or heat got in the way, and how smooth it was.
public static class BenchRule
{
    // Average FPS and the "1% low" (the FPS of the slowest 1% of frames) from frame timestamps in 100 ns units.
    // Frames in the latest second that has arrived. Windows hands frame events over in batches, so counting arrivals each second jumps around.
    // Null until the first frames arrive, zero once nothing has arrived for three seconds: the app stopped drawing.
    public static int? LastSecond(List<long> stamps, long now)
    {
        if (stamps.Count == 0) return null;
        long last = stamps.Max();
        return now - last > 30_000_000 ? 0 : stamps.Count(s => s > last - 10_000_000);
    }

    public static (double? Fps, double? Low) Fps(List<long> stamps)
    {
        if (stamps.Count < 10) return (null, null);
        stamps.Sort();
        var gaps = new List<double>(stamps.Count - 1);
        for (int i = 1; i < stamps.Count; i++) gaps.Add((stamps[i] - stamps[i - 1]) / 1e7);
        double span = (stamps[^1] - stamps[0]) / 1e7;
        if (span <= 0) return (null, null);
        gaps.Sort();
        double slow = gaps[Math.Min(gaps.Count - 1, (int)Math.Floor(gaps.Count * 0.99))];
        return (gaps.Count / span, slow > 0 ? 1 / slow : null);
    }

    public static (string Verdict, List<BenchFinding> Findings) Analyze(IReadOnlyList<BenchSample> all, double? fps, double? low)
    {
        var f = new List<BenchFinding>();
        if (all.Count < 5) return ("The test was too short to tell", f);
        var s = all.Count > 30 ? all.Where(x => x.T > 10).ToList() : all.ToList(); // the first seconds are loading
        static string P(double v) => $"{v * 100:0}%";

        double core = s.Average(x => x.CpuCore), cpu = s.Average(x => x.Cpu);
        var gpus = s.Where(x => x.Gpu != null).Select(x => x.Gpu!.Value).ToList();
        double? gpu = gpus.Count > 0 ? gpus.Average() : null;
        string? limit = null;
        if (gpu >= 0.9)
        {
            limit = "the graphics card";
            f.Add(new("limit", "The graphics card is the limit",
                $"It was {P(gpu.Value)} busy on average. Lowering the resolution or graphics quality gives the most FPS; a faster graphics card would help most."));
        }
        else if (core >= 0.9 || cpu >= 0.85)
        {
            limit = "the processor";
            f.Add(new("limit", "The processor is the limit",
                (gpu != null ? $"Its busiest core averaged {P(core)} while the graphics card was only {P(gpu.Value)} busy. " : $"Its busiest core averaged {P(core)}. ")
                + "Lower settings that load the processor, like view distance, crowds or physics, and close apps running in the background."));
        }
        else f.Add(new("ok", "Nothing was maxed out", fps != null
            ? "The processor and graphics card had room to spare, so the frame rate is probably capped by V-Sync or a frame limit."
            : "The processor and graphics card had room to spare."));

        var peak = s.MaxBy(x => x.MemUsed / x.MemTotal);
        double share = peak.MemUsed / peak.MemTotal, app = s.Max(x => x.AppMem);
        var mem = $"It peaked at {peak.MemUsed:0.0} of {peak.MemTotal:0} GB; the app itself used {app:0.0} GB.";
        if (share >= 0.9) f.Add(new("warn", "Memory is nearly full", mem + " Windows moves data to the disk when memory runs out, which causes stutters. Closing other apps helps."));
        else if (share >= 0.8) f.Add(new("note", "Memory is getting tight", mem));
        else f.Add(new("ok", "Enough memory", mem));

        // Slowing down: the processor's speed in the last third of the test against the first third, under load.
        var perfs = s.Where(x => x.CpuPerf != null && x.Cpu > 0.3).Select(x => x.CpuPerf!.Value).ToList();
        double drop = perfs.Count >= 9 ? 1 - perfs.TakeLast(perfs.Count / 3).Average() / perfs.Take(perfs.Count / 3).Average() : 0;
        double? cpuT = s.Max(x => x.CpuTemp), gpuT = s.Max(x => x.GpuTemp);
        if (cpuT >= 90) f.Add(new("warn", "The processor ran hot",
            $"It reached {cpuT:0}°" + (drop >= 0.1 ? $" and slowed down by {P(drop)} to cool off." : ".") + " Check that the fans and vents are clean."));
        else if (drop >= 0.1) f.Add(new("warn", "The processor slowed down", $"Its speed dropped by {P(drop)} during the test, from heat or power limits."));
        if (gpuT >= 85) f.Add(new("warn", "The graphics card ran hot", $"It reached {gpuT:0}°. Check its fans, or set a frame limit to lower the load."));
        if (cpuT is null or < 90 && gpuT is null or < 85 && drop < 0.1 && (cpuT != null || gpuT != null))
            f.Add(new("ok", "Temperatures were fine", (cpuT, gpuT) switch
            {
                ({ } c, { } g) => $"The processor peaked at {c:0}° and the graphics card at {g:0}°.",
                ({ } c, null) => $"The processor peaked at {c:0}°.",
                _ => $"The graphics card peaked at {gpuT:0}°.",
            }));

        if (fps != null && low != null && low < fps * 0.5)
            f.Add(new("warn", "It stutters", $"It ran at {fps:0} fps on average, but the slowest 1% of frames were at {low:0} fps, which you feel as stutters."));

        var verdict = fps is { } v ? $"{v:0} fps on average" + (limit != null ? $", limited by {limit}" : "")
            : limit != null ? $"Limited by {limit}" : "It runs with room to spare";
        return (verdict, f);
    }
}

// Daily goals: the positive side of limits ("at least 3h of Productivity a day").
public static class GoalRule
{
    public static bool Reached(double done, int minutes) => minutes > 0 && done >= minutes;

    public static Alert Message(string kind, string target, int minutes) =>
        new("goal", $"Goal reached: {LimitRule.Fmt(TimeSpan.FromMinutes(minutes))} of {(kind == "focus" ? "focus" : target)}", "That's today's goal done.");
}

// Projects: time goes to the first project with a keyword in the window's title, the app's file name or the site.
public static class ProjectRule
{
    public static string[] Keywords(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static long? Match(IReadOnlyList<(long Id, string[] Keywords)> projects, params string?[] texts)
    {
        foreach (var (id, words) in projects)
            foreach (var w in words)
                foreach (var t in texts)
                    if (t != null && t.Contains(w, StringComparison.OrdinalIgnoreCase)) return id;
        return null;
    }
}

// Disk space, new startup programs, camera and microphone: the wording, and the few decisions that aren't just reads.
public static class WatchRule
{
    // Low: under 10% free, but never nagging a big drive that still has 20 GB (both adjustable).
    public static bool DiskLow(long free, long total) =>
        total > 0 && free < Math.Min(total * Thresholds.Current.DiskFreeShare, Thresholds.Current.DiskFreeFloor);

    public static Alert Disk(string drive, long free, long total) =>
        new("disk", $"{drive.TrimEnd('\\')} is almost full", $"{Gb(free)} free of {Gb(total)}. Windows slows down as a drive fills up.");

    static string Gb(long b) => b < 10L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : $"{b / (double)(1L << 30):0} GB";

    // Startup entries not seen before. Sundial's own entry is the user's switch in Settings, not news.
    public static List<string> NewStartup(IEnumerable<string> known, IEnumerable<string> now) =>
        now.Except(known, StringComparer.OrdinalIgnoreCase).Where(k => !k.Equals("HKCU Run\\Sundial", StringComparison.OrdinalIgnoreCase)).ToList();

    public static Alert Startup(string key, string command)
    {
        var name = key[(key.LastIndexOf('\\') + 1)..];
        if (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return new("startup", $"{name} now starts with Windows",
            $"{ProgramOf(command)}. If you didn't add it, turn it off in Task Manager, Startup apps.");
    }

    // The program a startup command runs, without its arguments.
    public static string ProgramOf(string command)
    {
        var c = command.Trim();
        if (c.StartsWith('"') && c.IndexOf('"', 1) is > 0 and var q) return c[1..q];
        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c;
    }

    // "C:#Program Files#Discord#Discord.exe" -> "Discord"; "Microsoft.WindowsCamera_8wekyb3d8bbwe" -> "WindowsCamera".
    public static string AppName(string consentKey)
    {
        if (consentKey.Contains('#')) return Path.GetFileNameWithoutExtension(consentKey.Replace('#', '\\'));
        var family = consentKey.Split('_')[0];
        return family[(family.LastIndexOf('.') + 1)..];
    }

    // Remote Desktop: news when it is on now and wasn't at the last look; on at the very first look is worth saying too.
    public static bool RemoteTurnedOn(string? lastSeen, bool on) => on && lastSeen != "1";

    public static Alert RemoteOn() => new("remote", "Remote Desktop is turned on",
        "Others can connect to this PC with Remote Desktop. If you didn't turn it on, turn it off in Settings, System, Remote Desktop.");

    public static Alert RemoteConnected(DateTime at) => new("remote", "Someone connected to this PC remotely",
        $"A Remote Desktop connection to your session started at {at:HH:mm}. If it wasn't you, sign out and change your password.");

    // Poor or snoozed is what Windows Security shows in red or yellow; not monitored means no provider reports, so stay quiet.
    public static Alert? Protection(string provider, int health) => health is 2 or 3
        ? new("protection", provider == "firewall" ? "The firewall is off" : "Virus protection is off or out of date",
            provider == "firewall" ? "Windows Security says your firewall is off. Turn it back on in Windows Security, Firewall."
                : "Windows Security says your antivirus is off or out of date. Open Windows Security, Virus protection, to fix it.")
        : null;

    public static Alert Device(string device, string app) =>
        new("privacy", $"{app} is using your {(device == "webcam" ? "camera" : "microphone")}", "Sundial tells you once a day for each app.");
}

// A slow leak: memory that keeps climbing for 2 hours and never comes back down, with no more processes than before
// (a browser opening tabs grows too, but with more processes). Fed every 10 minutes; a few numbers per program.
public sealed class LeakWatch
{
    public const int Samples = 12; // 2 hours at one every 10 minutes
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
        { "Memory Compression", "System", "Registry", "Secure System", "vmmem", "vmmemWSL" }; // Windows' own, and VMs that grow by design
    readonly Dictionary<string, Queue<(long Mem, int Count)>> _seen = new(StringComparer.OrdinalIgnoreCase);

    public List<Alert> Sample(IEnumerable<(string Name, long Mem, int Count)> programs)
    {
        var alerts = new List<Alert>();
        var now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, mem, count) in programs)
        {
            if (Skip.Contains(name)) continue;
            now.Add(name);
            if (!_seen.TryGetValue(name, out var q)) _seen[name] = q = new();
            q.Enqueue((mem, count));
            if (q.Count > Samples) q.Dequeue();
            if (Leaking(q.ToList()) is ({ } from, { } to)) alerts.Add(Message(name, from, to));
        }
        foreach (var gone in _seen.Keys.Where(k => !now.Contains(k)).ToList()) _seen.Remove(gone); // closed: start over
        return alerts;
    }

    // The lowest point of each half hour keeps rising, ending at least 1.5x and 512 MB (adjustable) above where it started.
    public static (long? From, long? To) Leaking(IReadOnlyList<(long Mem, int Count)> s)
    {
        if (s.Count < Samples || s[^1].Count > s[0].Count) return (null, null);
        int q = s.Count / 4;
        var floors = Enumerable.Range(0, 4).Select(i => s.Skip(i * q).Take(q).Min(x => x.Mem)).ToList();
        for (int i = 1; i < 4; i++) if (floors[i] <= floors[i - 1]) return (null, null);
        return floors[3] - floors[0] >= Thresholds.Current.LeakGrowth && floors[3] >= floors[0] * 1.5 ? (floors[0], floors[3]) : (null, null);
    }

    static string Gb(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : $"{b >> 20} MB";

    public static Alert Message(string name, long from, long to) => new("leak", $"{name} may be leaking memory",
        $"It grew from {Gb(from)} to {Gb(to)} over the last 2 hours and never came back down. Restarting it gives the memory back.");
}

// Restart reminders: a long time since the last restart, or Windows Update waiting on one.
public static class RestartRule
{
    // At 14 days (adjustable), then every 3 days, so it reminds without nagging.
    public static Alert? Uptime(double days) => Thresholds.Current.RestartDays is var start && days >= start && ((int)days - start) % 3 == 0
        ? new("restart", $"Your PC hasn't restarted in {(int)days} days", "A restart clears out memory and finishes pending updates, and Windows runs smoother after one.")
        : null;

    // Windows asks on its own at first, so Sundial only speaks up once an update has waited a full day.
    public static Alert? Update(DateTime? pendingSince, DateTime now) => pendingSince is { } since && now - since >= TimeSpan.FromDays(1)
        ? new("restart", "Windows Update is waiting for a restart", $"Updates have been ready since {since:dddd}. Restart when it suits you to finish installing them.")
        : null;
}

// A background program reading and writing heavily for 10 minutes: an updater, indexer, backup, or something stuck.
public sealed class DiskWatch
{
    static double Busy => Thresholds.Current.DiskIoRate; // bytes a second, on average
    static TimeSpan Sustain => Thresholds.Current.DiskIoWindow;
    // Windows' own I/O (paging, caching) and Sundial: nothing the user can close.
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase) { "System", "Registry", "Memory Compression", "Secure System", "Sundial.Agent.exe" };
    readonly Dictionary<string, (DateTime Since, double Sum, int N)> _busy = new(StringComparer.OrdinalIgnoreCase);

    public List<Alert> Sample(IReadOnlyDictionary<string, double> rates, DateTime now, string? foreground)
    {
        var alerts = new List<Alert>();
        foreach (var gone in _busy.Keys.Where(k => !rates.ContainsKey(k)).ToList()) _busy.Remove(gone);
        foreach (var (name, rate) in rates)
        {
            // In front, or dropped well below: a pause in a busy stretch ends it.
            if (Skip.Contains(name) || string.Equals(name, foreground, StringComparison.OrdinalIgnoreCase) || rate < Busy / 2) { _busy.Remove(name); continue; }
            var b = _busy.TryGetValue(name, out var x) ? x : (now, 0, 0);
            _busy[name] = b = (b.Since, b.Sum + rate, b.N + 1);
            if (now - b.Since >= Sustain && b.Sum / b.N >= Busy) alerts.Add(Message(name, b.Sum / b.N));
        }
        return alerts;
    }

    public static Alert Message(string name, double rate) => new("diskio", $"{name} is reading and writing a lot",
        $"About {rate / (1 << 20):0} MB a second for {Sustain.TotalMinutes:0} minutes, in the background. It can slow everything else down. If you don't know why, see what it's doing or close it.");
}
