namespace Sundial.App;

// One day of how the PC ran, in numbers that can be compared between days. Null: not recorded.
// Programs: by exe file name, average memory in bytes and share of the processor (0..1) over the time the PC was recorded.
public sealed record DayStat(DateTime Day, int Samples, double Mem, double Cpu, double? GpuTemp, double? CpuTemp, Dictionary<string, (double Mem, double Cpu)> Programs);

// Something that moved to a new level and stayed there. Metric: "memory", "processor", "gputemp", "cputemp" or "crashes".
// Before and After: the usual level on each side, in Unit: "percent" (0..100), "celsius" or "count" (a day). Points: one per day, same unit.
public sealed record Shift(string Metric, string Title, string Unit, DateTime Day, double Before, double After, bool Worse, List<(DateTime Day, double Value)> Points, List<Suspect> Suspects);

// What may be behind it. Why: the evidence, in one sentence. Likely: measured (this program itself grew by a good part of the shift), not just close in time.
public sealed record Suspect(string Name, string Why, bool Likely, Change? Change = null);

// How one number compares in the days before and after a change. Worse: null when it is about the same.
public sealed record Effect(string Label, string Unit, double Before, double After, bool? Worse);

public sealed record ChangeReport(List<DayStat> Days, int DaysNeeded, List<Shift> Shifts, List<Change> Timeline);

// Learns what is normal for this PC from Sundial's own history, and finds the days it moved. Everything here is pure except Report.
public static class Shifts
{
    public const int History = 60; // days looked back
    const int Needed = 14; // recorded days before anything is said
    const int Side = 5; // at least this many on each side of a shift
    const int Near = 7; // days compared on each side when looking for the reason

    // Least: the smallest move a person would notice. Steady: the day-to-day difference even the steadiest PC has.
    sealed record Metric(string Name, string Label, string Unit, double Least, double Steady, string Worse, string Better);
    static readonly Metric Memory = new("memory", "Memory while the PC is quiet", "percent", 4, 0.5, "Your PC started using more memory", "Your PC started using less memory");
    static readonly Metric Processor = new("processor", "Processor while the PC is quiet", "percent", 3, 0.3, "Your processor started working more", "Your processor started working less");
    static readonly Metric GpuTemp = new("gputemp", "Graphics card temperature", "celsius", 3, 0.3, "Your graphics card started running hotter", "Your graphics card started running cooler");
    static readonly Metric CpuTemp = new("cputemp", "Processor temperature", "celsius", 4, 0.3, "Your processor started running hotter", "Your processor started running cooler");
    static readonly Metric Crashes = new("crashes", "Crashes a day", "count", 1, 0.3, "Programs started crashing more often", "Programs started crashing less often");
    static readonly Metric[] All = [Memory, Processor, GpuTemp, CpuTemp, Crashes];

    public static ChangeReport Report(DateTime today)
    {
        DateTime to = today.Date, from = to.AddDays(-History); // today is left out: a day that isn't over can't be compared with whole ones
        var reading = Task.Run(() => Changes.Read(from, to.AddDays(1)));
        var days = Data.DayStats(from, to);
        var changes = reading.GetAwaiter().GetResult();
        Dictionary<string, string>? names = null; // read only when there is a program to name
        string Name(string exe) => (names ??= Data.Programs(from, to).Programs.GroupBy(p => p.Exe, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase)).GetValueOrDefault(exe) ?? Bare(exe);
        return new(days, Needed, Find(days, changes, Name, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes), changes);
    }

    static string Bare(string exe) => Path.GetFileNameWithoutExtension(exe);

    // Newest first.
    public static List<Shift> Find(List<DayStat> days, List<Change> changes) => Find(days, changes, Bare, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    // name: what to call a program, from its file name. ram: this PC's memory in bytes, to compare a program with the shift.
    static List<Shift> Find(List<DayStat> days, List<Change> changes, Func<string, string> name, double ram)
    {
        var shifts = new List<Shift>();
        foreach (var m in All)
        {
            var points = Series(m, days, changes);
            var at = Moves(m, points);
            for (int i = 1; i < at.Count - 1; i++)
            {
                double before = Median(Values(points[at[i - 1]..at[i]])), after = Median(Values(points[at[i]..at[i + 1]]));
                if (Math.Abs(after - before) < m.Least) continue;
                var day = points[at[i]].Day;
                List<DayStat> Stats(IEnumerable<(DateTime Day, double)> of) => of.Select(p => days.First(d => d.Day == p.Day)).ToList();
                var suspects = Suspects(m, day, after - before, Stats(points[at[i - 1]..at[i]].TakeLast(Near)), Stats(points[at[i]..at[i + 1]].Take(Near)), changes, name, ram);
                shifts.Add(new(m.Name, after > before ? m.Worse : m.Better, m.Unit, day, before, after, after > before, points[at[i - 1]..at[i + 1]], suspects)); // not the days past the next move: they are at neither level
            }
        }
        return shifts.OrderByDescending(s => s.Day).ToList();
    }

    static List<(DateTime Day, double Value)> Series(Metric m, List<DayStat> days, List<Change> changes)
    {
        if (m != Crashes)
            return days.Select(d => (d.Day, Value: m == Memory ? d.Mem * 100 : m == Processor ? d.Cpu * 100 : m == GpuTemp ? d.GpuTemp : d.CpuTemp))
                .Where(p => p.Value != null).Select(p => (p.Day, p.Value!.Value)).ToList();
        // Windows' logs only go back so far. Days before their oldest entry are unknown, not free of crashes.
        var log = changes.Where(c => c.Kind is "crash" or "stop" or "windows").Select(c => c.At.Date).DefaultIfEmpty(DateTime.MaxValue).Min();
        if (Changes.CrashesSince.Date > log) log = Changes.CrashesSince.Date;
        var count = changes.Where(c => c.Kind == "crash").GroupBy(c => c.At.Date).ToDictionary(g => g.Key, g => (double)g.Sum(c => c.Count));
        return days.Where(d => d.Day >= log).Select(d => (d.Day, count.GetValueOrDefault(d.Day))).ToList();
    }

    static double[] Values(IEnumerable<(DateTime Day, double Value)> points) => points.Select(p => p.Value).ToArray();

    static double Median(IEnumerable<double> values)
    {
        var a = values.Order().ToArray();
        return a.Length == 0 ? 0 : (a[(a.Length - 1) / 2] + a[a.Length / 2]) / 2;
    }

    // Where a series moved to a new level: the place of the first day at each, between 0 and the number of days.
    static List<int> Moves(Metric m, List<(DateTime Day, double Value)> points)
    {
        List<int> at = [0, points.Count];
        if (points.Count >= Needed) Split(m, Values(points), 0, points.Count, at);
        at.Sort();
        return at;
    }

    // Finds the day a series moved to a new level, then looks again on each side of it (binary segmentation). The numbers here, in Twice
    // and in Clear are tuned on thousands of invented histories, so that about one page in fifty shows a move that isn't there.
    static void Split(Metric m, double[] all, int from, int to, List<int> at)
    {
        var x = all[from..to];
        if (x.Length < 2 * Side) return;
        // The cut that leaves the least unexplained, by one level for the days before it and one for the rest.
        double[] before = x.Select((_, i) => Spread(x[..i])).ToArray(), after = x.Select((_, i) => Spread(x[i..])).ToArray();
        int k = Enumerable.Range(Side, x.Length - 2 * Side + 1).MinBy(i => before[i] + after[i]);
        // It has to fit better than a straight line too: a slow drift (the seasons, a PC filling up) has no day on which something changed.
        double mid = (x.Length - 1) / 2.0, mean = x.Average(), slope = x.Select((v, i) => (i - mid) * (v - mean)).Sum() / x.Select((_, i) => (i - mid) * (i - mid)).Sum();
        double line = Unlikely(m, x.Select((v, i) => v - slope * i).ToArray());
        int[] cuts = Clear(m, x[..k], x[k..]) && line - Unlikely(m, x[..k], x[k..]) >= 5 ? [k] : Twice(m, x, before, after, line);
        if (cuts.Length == 0) return;
        at.AddRange(cuts.Select(c => from + c));
        int[] ends = [from, .. cuts.Select(c => from + c), to];
        for (int i = 1; i < ends.Length; i++) Split(m, all, ends[i - 1], ends[i], at);
    }

    // Up and up again looks like a drift, and up and back like nothing at all, until both moves are looked for at once: the best two cuts, or none.
    // Each has to be as clear as a single one, and together they have to beat the line by more, with a thousand pairs to choose from.
    // shortcut: three moves in a row that no one or two cuts explain are missed, look for three cuts when more than 60 days are looked back.
    static int[] Twice(Metric m, double[] x, double[] before, double[] after, double line)
    {
        var (least, a, b) = (double.MaxValue, 0, 0);
        var middle = new double[x.Length]; // the days between the cuts, lowest first
        for (int i = Side; i <= x.Length - 2 * Side; i++)
            for (int j = i + 1, n = 1; j <= x.Length - Side; j++, n++)
            {
                // One day more, put in its place: sorting them all again for every pair takes too long.
                int p = n - 1;
                for (; p > 0 && middle[p - 1] > x[j - 1]; p--) middle[p] = middle[p - 1];
                middle[p] = x[j - 1];
                double sum = before[i] + after[j];
                for (int q = 0; q < n / 2; q++) sum += middle[n - 1 - q] - middle[q]; // the same as Spread
                if (n >= Side && sum < least) (least, a, b) = (sum, i, j);
            }
        return a > 0 && Clear(m, x[..a], x[a..b]) && Clear(m, x[a..b], x[b..]) && line - Unlikely(m, x[..a], x[a..b], x[b..]) >= 14 ? [a, b] : [];
    }

    // Minus the log likelihood of the days, given one level for each part. Measured from the median, so one odd day neither makes a move nor hides one.
    static double Unlikely(Metric m, params double[][] parts)
    {
        int n = parts.Sum(p => p.Length);
        return n * Math.Log(parts.Sum(Spread) / n + m.Steady);
    }

    static double Spread(double[] x) { double mid = Median(x); return x.Sum(v => Math.Abs(v - mid)); }

    // Whether two stretches of days are at different levels: by enough to notice, by more than twice what is usual between days, and far
    // likelier than one level for both. Days resemble the day before them, so n days are worth less than n separate ones.
    static bool Clear(Metric m, double[] a, double[] b)
    {
        double was = Median(a), now = Median(b);
        var rest = a.Select(v => v - was).Concat(b.Select(v => v - now)).ToArray();
        if (Math.Abs(now - was) < Math.Max(m.Least, 2 * rest.Average(Math.Abs))) return false;
        double mean = rest.Average(), all = rest.Sum(v => (v - mean) * (v - mean)), next = rest.Zip(rest.Skip(1), (x, y) => (x - mean) * (y - mean)).Sum();
        double alike = all == 0 ? 0 : Math.Clamp(next / all, 0, 0.8);
        return (Unlikely(m, [.. a, .. b]) - Unlikely(m, a, b)) * (1 - alike) / (1 + alike) >= 8;
    }

    // Each day's temperature as it would have been at this PC's usual load, so a day of gaming doesn't read as a PC that runs hotter.
    // Cells: readings and their sum, per day and step of load. A reading is the usual temperature at its load plus how much hotter
    // its day ran; working out one from the other settles both in a few rounds.
    public static Dictionary<int, double> SameLoad(List<(int Day, int Load, int N, double Sum)> cells)
    {
        Dictionary<int, double> day = [], load = [];
        for (int round = 0; round < 20; round++)
        {
            load = cells.GroupBy(c => c.Load).ToDictionary(g => g.Key, g => g.Sum(c => c.Sum - c.N * day.GetValueOrDefault(c.Day)) / g.Sum(c => c.N));
            day = cells.GroupBy(c => c.Day).ToDictionary(g => g.Key, g => g.Sum(c => c.Sum - c.N * load[c.Load]) / g.Sum(c => c.N));
        }
        double usual = cells.Sum(c => c.N * load[c.Load]) / Math.Max(1, cells.Sum(c => c.N));
        return day.ToDictionary(d => d.Key, d => d.Value + usual);
    }

    // Best first, at most three. move: how far the level went, up or down.
    static List<Suspect> Suspects(Metric m, DateTime day, double move, List<DayStat> before, List<DayStat> after, List<Change> changes, Func<string, string> name, double ram)
    {
        var likely = new List<(double Part, Suspect Suspect)>();
        // The day found can be one or two off, so a change next to it counts too, nearest first.
        var close = changes.Where(c => (c.At.Date - day).Days is >= -3 and <= 1 && c.Kind is not ("crash" or "stop")).OrderBy(c => Math.Abs((c.At.Date - day).Days)).ThenBy(c => c.Kind == "startup").ToList();
        var measured = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // names of the programs whose own use is known

        if (m == Memory || m == Processor)
            foreach (var exe in before.Concat(after).SelectMany(d => d.Programs.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (exe == "Memory Compression") continue; // Windows making room: what full memory leads to, not a reason for it
                double Use(DayStat d) => !d.Programs.TryGetValue(exe, out var p) ? 0 : m == Memory ? p.Mem : p.Cpu;
                double[] was = before.Select(Use).ToArray(), now = after.Select(Use).ToArray();
                double a = Median(was), b = Median(now), part = (b - a) / (move / 100 * (m == Memory ? ram : 1));
                var called = name(exe);
                measured.Add(called);
                // A third of the shift or more, and so on nearly every day: not one long evening in a game.
                if (part < 1 / 3.0 || was.Sum(w => now.Count(n => (n - w) * move > 0)) < 0.9 * was.Length * now.Length) continue;
                var c = close.FirstOrDefault(c => (c.Kind == "update" || c.Kind == (move > 0 ? "install" : "remove") || c.Kind == "startup" && Off(c) == move < 0) && Is(c, exe, called));
                string Much(double v) => m == Memory ? NetRow.Size(v) : $"{v * 100:0.#}% of the processor";
                var use = move > 0 ? $"It now uses {Much(b)} on average, up from {(a < b / 20 ? "none" : Much(a))}."
                    : b < a / 20 ? $"It used {Much(a)} on average, and now none." : $"It now uses {Much(b)} on average, down from {Much(a)}.";
                likely.Add((part, new(c != null && called == Bare(exe) ? c.Name : called, c == null ? use : $"{Did(c)} {When(c, day, "that day")}. {use}", true, c)));
            }
        else if (m == Crashes)
            foreach (var c in close.Where(c => c.Kind is "update" or "install" or "remove"))
            {
                // Its own crashes are most of them on the bad side, and few on the good one.
                var (bad, good) = move > 0 ? (after, before) : (before, after);
                int Count(List<DayStat> days, bool own) => changes.Where(x => x.Kind == "crash" && days.Any(d => d.Day == x.At.Date) && (!own || Is(c, x.Exe ?? x.Name, x.Name))).Sum(x => x.Count);
                int its = Count(bad, true), all = Count(bad, false);
                if (its < 3 || its * 2 < all || Count(good, true) * 3 * bad.Count > its * good.Count) continue;
                likely.Add(((double)its / all, new(c.Name, $"{Did(c)} {When(c, day, "that day")}. {(its == all ? "All" : $"{its} of the")} {all} crashes in the {bad.Count} days {(move > 0 ? "after" : "before")} were its own.", true, c)));
            }

        // The rest only happened around the same time. A program whose own use is known, and didn't grow, is not named.
        bool Could(Change c) => m == GpuTemp ? c.Kind == "driver" && Graphics(c)
            : c.Kind == "windows" || c.Kind == "driver" && (m == Crashes || m == CpuTemp && !Graphics(c))
            || (m == Memory || m == Processor) && (c.Kind == (move > 0 ? "install" : "remove") || c.Kind == "startup" && Off(c) == move < 0) && !before.Concat(after).Any(d => c.Exe != null && d.Programs.ContainsKey(c.Exe)) && !measured.Any(p => Named(c, p));
        var weak = close.Where(c => c.At.Date <= day && c.At.Date >= day.AddDays(-2) && likely.All(l => l.Suspect.Change != c) && Could(c))
            .Select(c => new Suspect(c.Name, $"{Did(c)} {When(c, day, "the same day")}.", false, c));
        return likely.OrderByDescending(l => l.Part).Select(l => l.Suspect).DistinctBy(s => s.Name).Concat(weak).Take(3).ToList();
    }

    static bool Is(Change c, string exe, string called) => exe.Equals(c.Exe, StringComparison.OrdinalIgnoreCase) || Named(c, called)
        || c.Folder is { Length: > 0 } folder && File.Exists(Path.Combine(folder, exe));

    // "Chat" is "Chat 4.2" too, but not "Chatter".
    static bool Named(Change c, string called) => c.Name.Equals(called, StringComparison.OrdinalIgnoreCase) || c.Name.StartsWith(called + " ", StringComparison.OrdinalIgnoreCase);

    // By its name: a card's own, or "graphics driver". "Many drivers at once" may have one among them.
    static bool Graphics(Change c) => new[] { "graphics", "geforce", "radeon", "rtx", "quadro", "display", "video", "drivers" }.Any(w => c.Name.Contains(w, StringComparison.OrdinalIgnoreCase));

    static bool Off(Change c) => c.Detail.StartsWith("No longer"); // a startup entry switched off, see Changes
    public static bool Unsure(Change c) => c.Detail.StartsWith("Installed or"); // an "update" that may have been the first install, see Changes

    static string Did(Change c) => c.Kind switch { "install" or "windows" => "Installed", "remove" => "Removed", "driver" => "New driver", "startup" => Off(c) ? "Stopped from starting with Windows" : "Set to start with Windows", _ => Unsure(c) ? "Installed or updated" : "Updated" };

    static string When(Change c, DateTime day, string same) => (c.At.Date - day).Days switch { 0 => same, -1 => "the day before", 1 => "the day after", _ => $"on {c.At:d MMMM}" };

    // Up to 7 recorded days on each side of one change. Empty while there are too few to say.
    public static List<Effect> Around(Change change, List<DayStat> days, List<Change> changes)
    {
        const int few = 4;
        var effects = new List<Effect>();
        foreach (var m in All)
        {
            var points = Series(m, days, changes);
            var at = Moves(m, points);
            var moves = at[1..^1].Select(i => points[i].Day).ToList();
            // The day itself is part before and part after, so it counts for neither. When the level moved on another day, something else
            // moved it, and only the days up to there say anything about this change.
            var day = change.At.Date;
            DateTime from = moves.LastOrDefault(d => d < day.AddDays(-1)), to = moves.Find(d => d > day.AddDays(1)) is var next && next == default ? DateTime.MaxValue : next;
            var before = Values(points.Where(p => p.Day >= from && p.Day < day).TakeLast(Near));
            var after = Values(points.Where(p => p.Day > day && p.Day < to).Take(Near));
            if (before.Length < few || after.Length < few) continue;
            double a = Median(before), b = Median(after);
            int here = moves.FindIndex(d => (d - day).Duration() <= TimeSpan.FromDays(1)) + 1;
            if (here > 0) (a, b) = (Median(Values(points[at[here - 1]..at[here]])), Median(Values(points[at[here]..at[here + 1]]))); // the same numbers as in Find
            // Only a level that moved around this very day is worse or better, so no entry says more than the headline: with a hundred to open, some would by chance.
            effects.Add(new(m.Label, m.Unit, a, b, here > 0 ? b > a : null));
        }
        return effects;
    }

    public static string Label(Shift s) => All.First(m => m.Name == s.Metric).Label;

    // "from 38% to 47% while the PC is quiet"
    public static string Move(Shift s)
    {
        string Level(double v) => s.Unit switch { "celsius" => $"{v:0}°C", "count" => v == 0 ? "none" : $"{v:0.#} a day", _ => $"{v:0}%" };
        return $"from {Level(s.Before)} to {Level(s.After)}{s.Unit switch { "percent" => " while the PC is quiet", "celsius" => " when equally busy", _ => "" }}";
    }

    // The page's headline and the line under it.
    public static (string Title, string Note) Verdict(ChangeReport r)
    {
        int left = r.DaysNeeded - r.Days.Count;
        if (left > 0) return ("Still learning what is normal for this PC", $"That takes {r.DaysNeeded} recorded days. Use your PC as usual, and look again after {left} more {(left == 1 ? "day" : "days")}.");
        if (r.Shifts.Count == 0)
            return ("No clear change in how your PC runs", $"Sundial found no day on which memory{(r.Days.Any(d => d.GpuTemp != null || d.CpuTemp != null) ? ", the processor or a temperature" : " or the processor")} moved to a new level and stayed there. A new change takes about {Side} days to show up.");
        var s = r.Shifts[0];
        var why = s.Suspects.FirstOrDefault() switch
        {
            { Likely: true } p => $"{p.Name} is the likeliest reason.",
            { } p => $"Closest in time: {p.Name}, but nothing measured ties it to this.",
            null => "Nothing recorded around then explains it.",
        };
        return r.Shifts.Count == 1 ? (s.Title, $"{s.Day:dddd, d MMMM}: {Move(s)}. {why}")
            : ($"{r.Shifts.Count} things have changed in how your PC runs", $"The latest: {char.ToLowerInvariant(s.Title[0])}{s.Title[1..]} on {s.Day:dddd, d MMMM}. {why}");
    }

    // Self-check on invented days: finds what moved and what is behind it, and stays quiet about a PC that is only being used.
    public static bool Check()
    {
        var first = new DateTime(2026, 3, 2); // a Monday
        const double ram = 16.0 * (1L << 30), mb = 1 << 20;
        // Memory (percent) and graphics card temperature by day, with some noise that is the same on every run. Chat uses 1.1 GB on the days it is there.
        List<DayStat> Make(int n, Func<int, double> mem, Func<int, double>? heat = null, Func<int, bool>? chat = null)
        {
            var r = new Random(1);
            return Enumerable.Range(0, n).Select(i => new DayStat(first.AddDays(i), 900, (mem(i) + r.NextDouble() * 3) / 100, 0.04 + r.NextDouble() * 0.01, heat?.Invoke(i) + r.NextDouble(), null,
                new() { ["browser.exe"] = ((800 + r.Next(300)) * mb, 0.02), ["chat.exe"] = (chat?.Invoke(i) == true ? 1100 * mb : 0, 0.001) })).ToList();
        }
        List<Shift> Look(List<DayStat> days, params Change[] changes) => Find(days, [.. changes], Bare, ram);
        Change came = new(first.AddDays(20.5), "install", "Chat", "", "Chat.exe"), windows = new(first.AddDays(19.2), "windows", "Windows update", ""), driver = new(first.AddDays(12.4), "driver", "Graphics card driver", ""), starts = came with { At = came.At.AddMinutes(1), Kind = "startup" };

        // A step, on its day, with the program that made it before the update that only came close to it.
        var up = Make(32, i => i < 20 ? 40 : 47, chat: i => i >= 20);
        if (Look(up, starts, came, windows) is not [{ Metric: "memory", Worse: true, Suspects: [{ Name: "Chat", Likely: true } chat, { Likely: false }] } s] || s.Day != came.At.Date || chat.Change != came
            || chat.Why != "Installed that day. It now uses 1.1 GB on average, up from none.") return false;
        // Without a record of it, still measured. And nothing to say when no program grew.
        if (Look(up) is not [{ Suspects: [{ Name: "chat", Likely: true, Change: null }] }] || Look(Make(32, i => i < 20 ? 40 : 47)) is not [{ Suspects: [] }]) return false;
        // Gone again: better.
        if (Look(Make(32, i => i < 20 ? 47 : 40, chat: i => i < 20), came with { Kind = "remove" }) is not [{ Worse: false, Suspects: [{ Likely: true, Why: "Removed that day. It used 1.1 GB on average, and now none." }] }]) return false;
        // Two moves, newest first, the card's with its driver, and not as a proven reason.
        if (Look(Make(32, i => i < 20 ? 40 : 47, i => i < 12 ? 50 : 56, i => i >= 20), came, driver) is not [{ Metric: "memory" }, { Metric: "gputemp", Suspects: [{ Name: "Graphics card driver", Likely: false }] } hot]
            || hot.Day != driver.At.Date) return false;
        // The same level twice: each with the days at its own two levels, and not the ones after the next move.
        if (Look(Make(44, i => i < 23 ? 40 : i < 29 ? 47 : 60)) is not [{ } late, { } soon] || soon.Points[^1].Day != late.Day.AddDays(-1) || late.Points[0].Day != soon.Day) return false;
        // Up and up again, and up and back: each on its day, though no single one explains the days.
        if (Look(Make(45, i => i < 15 ? 40 : i < 30 ? 50 : 60)) is not [{ Worse: true } more, { Worse: true } some] || more.Day != first.AddDays(30) || some.Day != first.AddDays(15)) return false;
        if (Look(Make(45, i => i is < 15 or >= 30 ? 40 : 50)) is not [{ Worse: false } mended, { Worse: true } broke] || mended.Day != first.AddDays(30) || broke.Day != first.AddDays(15)) return false;
        // Noise, busy weekends, one odd day, a slow drift, too few days: nothing.
        if (Look(Make(45, _ => 40)).Count + Look(Make(45, i => i % 7 > 4 ? 52 : 40)).Count + Look(Make(45, i => i == 30 ? 90 : 40)).Count + Look(Make(45, i => 40 + i * 0.2 + i * 7 % 11 * 0.5)).Count
            + Look(Make(Needed - 1, i => i < 7 ? 40 : 60)).Count != 0) return false;
        // Crashes: a program that began to fail when it was updated.
        var fails = Enumerable.Range(0, 32).Where(i => i == 3 || i >= 22).Select(i => new Change(first.AddDays(i + 0.6), "crash", "Game", "", "game.exe")).ToList();
        if (Look(Make(32, _ => 40), [.. fails, windows, new(first.AddDays(22.3), "update", "Game", "", "game.exe")]) is not [{ Metric: "crashes", Worse: true, Suspects: [{ Name: "Game", Likely: true }] }]) return false;

        // Around the install memory moved; an update four days earlier isn't blamed for it, though most days after it are after the install too.
        var early = windows with { At = first.AddDays(16.5) };
        if (Around(came, up, [came]).Find(e => e.Label == Memory.Label) is not { Worse: true } mem || mem.Before != s.Before || mem.After != s.After || Around(early, up, [came]).Any(e => e.Worse != null)
            || Around(came with { At = first.AddDays(30) }, up, []).Count != 0) return false;
        // On a PC that fills up slowly no single change is to blame, whichever is opened.
        var slow = Make(32, i => 40 + i * 0.9);
        if (Look(slow).Count != 0 || Enumerable.Range(0, 32).Any(i => Around(windows with { At = first.AddDays(i + 0.5) }, slow, []).Any(e => e.Worse != null))) return false;
        // The same card at the same loads, one day mostly idle and one mostly in a game.
        if (SameLoad([(0, 0, 900, 900 * 40), (0, 18, 100, 100 * 70), (1, 0, 100, 100 * 40), (1, 18, 900, 900 * 70)]) is var level && Math.Abs(level[0] - level[1]) > 0.01) return false;
        return Verdict(new(up[..3], Needed, [], [])).Title.StartsWith("Still learning") && Verdict(new(up, Needed, [], [])).Title == "No clear change in how your PC runs"
            && Verdict(new(up, Needed, Look(up, came), [])) is { Title: "Your PC started using more memory", Note: var note } && note.EndsWith("Chat is the likeliest reason.");
    }
}
