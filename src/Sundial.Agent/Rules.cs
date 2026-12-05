namespace Sundial.Agent;

public readonly record struct Baseline(double Mem, long Samples);
public readonly record struct Alert(string Kind, string Title, string Detail);

// Daily app limits: which notification is due. Pure, so it is easy to test.
public static class LimitRule
{
    public static readonly TimeSpan WarnBefore = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RepeatEvery = TimeSpan.FromMinutes(30);

    // 0 = nothing, 1 = 5 minutes left, 2 = limit reached, 3+ = still going (every 30 min over).
    public static int Stage(TimeSpan used, TimeSpan limit)
    {
        if (used >= limit) return 2 + (int)((used - limit) / RepeatEvery);
        if (limit >= TimeSpan.FromMinutes(15) && limit - used <= WarnBefore) return 1;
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

    public static Alert BlockSoon(string app, TimeSpan grace) =>
        new("limit", $"{app} will be blocked in {Fmt(grace)}", $"Your time is up for today. Save your work, or open Blocks in Sundial for 15 more minutes.");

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

    public void Clear() => _until.Clear();
}

// How easily the CPU, memory and screen-time alerts fire. Set in Settings ("sensitivity": low / normal / high).
public sealed record Thresholds(double CpuBusy, TimeSpan CpuWindow, double MemFactor, long MemFloor, TimeSpan DayExtra, double DayShare, double MemLow)
{
    //                                       CPU share  for                     × usual  and at least    today ≥ avg + max(extra, share × avg)  RAM in use
    public static readonly Thresholds Low    = new(0.35, TimeSpan.FromMinutes(20), 4, 2L << 30,   TimeSpan.FromHours(2),    1.0,               0.95);
    public static readonly Thresholds Normal = new(0.20, TimeSpan.FromMinutes(10), 3, 1L << 30,   TimeSpan.FromHours(1),    0.5,               0.90);
    public static readonly Thresholds High   = new(0.10, TimeSpan.FromMinutes(5),  2, 512L << 20, TimeSpan.FromMinutes(30), 0.25,              0.85);

    public static Thresholds For(string? level) => level switch { "low" => Low, "high" => High, _ => Normal };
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
                        $"About {s.BusyCpuSum / s.BusyCount:P0} CPU for the last {(int)(now - s.BusySince.Value).TotalMinutes} minutes."));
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
            $"{load:P0} of {totalGb:0} GB in use. Using the most: {string.Join(", ", top)}. Closing one frees it up.");
    }
}

// A part running hot for 5 minutes: CPU 90°, GPU 85°, drive 70° and up. Then quiet for 2 hours for that sensor.
public sealed class TempWatch
{
    static readonly TimeSpan Sustain = TimeSpan.FromMinutes(5), Quiet = TimeSpan.FromHours(2);
    readonly Dictionary<string, DateTime> _hotSince = new(), _alerted = new();

    public static double? Limit(string kind) => kind switch { "cpu" => 90, "gpu" => 85, "drive" => 70, _ => null };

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
                $"{sensor} has been at {c:0}°C for 5 minutes. Check the fans and airflow, or close what's working it hardest."));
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
                        a = new("rule", $"CPU above {r.Value}%", $"{cpu:P0} for the last 5 minutes{(topCpu != null ? $". Busiest: {topCpu}" : "")}.");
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
