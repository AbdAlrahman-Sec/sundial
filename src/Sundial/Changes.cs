using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Sundial.App;

// Something that changed on this PC. Kind: "install", "update", "remove", "windows", "driver", "startup", "crash" or "stop" (the PC went off without shutting down).
// Exe and Folder: the program's file name and where it lives, when known, so it can be matched to what Sundial recorded of it.
// DayOnly: Windows kept the day, not the time. Count: how many times that day (crashes).
public sealed record Change(DateTime At, string Kind, string Name, string Detail, string? Exe = null, string? Folder = null, bool DayOnly = false, int Count = 1);

// What changed on this PC, from the records Windows keeps anyway. Read only when asked; nothing is stored and nothing runs in the background for it.
public static unsafe partial class Changes
{
    const StringComparison Any = StringComparison.OrdinalIgnoreCase;

    // One line of Windows Installer's log; a program in Windows' list of installed ones (Dated: its own date agrees with At. First: the age of its folder or shortcut,
    // Seen: when Sundial first recorded it, Sure: something would show it if it had been there before); a crash or freeze; a note that the PC had gone off
    // (Id: which of the three); a driver (Rank: the lower, the better its name); a device with the driver it was set up with.
    sealed record Setup(DateTime At, bool Removed, string Name, string Version, string Maker);
    sealed record Listed(DateTime At, string Name, string Version, string Maker, bool Hidden = false, bool Msi = false, bool DayOnly = false, bool Dated = false, DateTime? First = null, DateTime? Seen = null, bool Sure = false, string? Exe = null, string? Folder = null);
    sealed record Crash(DateTime At, string Path, bool Hung);
    sealed record Stop(DateTime At, int Id, bool Blue = false, DateTime? LastOn = null);
    sealed record Driver(DateTime At, string Name, string Version, string Maker, int Rank);
    sealed record Sight(DateTime At, string Device, string Version, string Maker);
    sealed record StoreApp(string Name, string? Folder, DateTime? Since);

    public static DateTime CrashesSince { get; private set; } // where the crash log begins, set by Read: days before it are unknown, not free of crashes

    // Newest first.
    public static List<Change> Read(DateTime from, DateTime to)
    {
        List<Change> all = [];
        if (Environment.GetEnvironmentVariable("SUNDIAL_DATA") is not { Length: > 0 }) all = OfThisPc(from);
        else if (Path.Combine(Data.Dir, "changes.json") is var file && File.Exists(file)) // another PC's data: this one's records don't belong with it
            Try(() => all = JsonSerializer.Deserialize<List<Change>>(File.ReadAllText(file), JsonSerializerOptions.Web) ?? []);
        return all.Where(c => c.At >= (c.DayOnly ? from.Date : from) && c.At <= to && (c.Kind == "crash" || c.Name != "Sundial" && c.Exe?.StartsWith("Sundial.", Any) != true)).OrderByDescending(c => c.At).ToList();
    }

    // A program that crashes day after day would bury the rest: from the third day on, its newest entry speaks for all of them. Both lists newest first.
    public static List<Change> Fold(List<Change> all)
    {
        var often = all.Where(c => c.Kind == "crash").GroupBy(c => (c.Name, c.Exe)).Where(g => g.Count() >= 3).ToDictionary(g => g.Key, g => g.ToList());
        return all.Where(c => c.Kind != "crash" || !often.TryGetValue((c.Name, c.Exe), out var g) || ReferenceEquals(c, g[0])).Select(c =>
        {
            if (c.Kind != "crash" || !often.TryGetValue((c.Name, c.Exe), out var g)) return c;
            var note = c.Detail.IndexOf(". ") is > 0 and var dot ? c.Detail[dot..] : "";
            return c with { Detail = $"On {g.Count} days since {g[^1].At:d MMMM}{note}", Count = g.Sum(x => x.Count) };
        }).ToList();
    }

    // One source that can't be read must not hide the others, whatever is wrong with it.
    static void Try(Action read) { try { read(); } catch (Exception) { } }

    static List<Change> OfThisPc(DateTime from)
    {
        List<Setup> setups = []; List<Crash> crashes = []; List<Stop> stops = []; List<(DateTime At, string Title)> updates = []; List<Sight> sights = []; List<Driver> drivers = [], packaged = [];
        List<Listed> listed = []; List<Change> crashed = [], store = [], startup = [];
        var before = from.AddDays(-60); // what was there earlier tells an update from a first install
        static string Query(DateTime since, string what) => $"*[System[({what}) and TimeCreated[@SystemTime>='{since.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}']]]";
        var since = DateTime.MaxValue; // when the log can't be read
        Try(() => EventLog.Read("Application", "*", e => since = e.At, oldest: true));
        CrashesSince = since;
        // Each log takes about a tenth of a second, so they are read side by side.
        Task.WaitAll(
            Task.Run(() =>
            {
                Try(() => EventLog.Read("Application", Query(before, "(Provider[@Name='MsiInstaller'] and (EventID=1033 or EventID=1034)) or (Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002)"), e =>
                {
                    if (e.Id is 1000 or 1002) { if (e.At >= from && (e.Text(e.Id == 1000 ? 10 : 5) is { Length: > 0 } path ? path : e.Text(0)) is { Length: > 0 } file) crashes.Add(new(e.At, file, e.Id == 1002)); }
                    else if (e.Text(3) is "0" or "1641" or "3010") setups.Add(new(e.At, e.Id == 1034, e.Text(0), e.Text(1), e.Text(4))); // it worked; the last two still want a restart
                }));
                Try(() => crashed = Crashes(crashes, StoreApps()));
            }),
            Task.Run(() =>
            {
                Try(() => EventLog.Read("System", Query(from, "(Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and EventID=19) or (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='EventLog'] and EventID=6008)"), e =>
                {
                    if (e.Id == 19) updates.Add((e.At, e.Text(0)));
                    else stops.Add(new(e.At, e.Id, e.Id == 1001 || e.Id == 41 && e.Number(0) != 0, e.Id == 6008 ? LastOn(e.Bytes) : null));
                }));
                Try(() => store = Store(updates, StoreApps()));
            }),
            Task.Run(() =>
            {
                Try(() => EventLog.Read("Microsoft-Windows-Kernel-PnP/Configuration", Query(before, "EventID=400"), e => { if (IsReal(e.Text(0))) sights.Add(new(e.At, e.Text(0), e.Text(4), e.Text(5))); }));
                Try(() => drivers = Devices(from, Moved(sights)));
            }),
            Task.Run(() => { Try(() => listed = Installed(from)); Try(() => startup = AtStartup()); }));
        List<Change> all = [.. crashed, .. store, .. startup];
        Try(() => all.AddRange(Programs(setups, listed, packaged)));
        Try(() => all.AddRange(Stops(stops)));
        Try(() => all.AddRange(Windows(updates)));
        Try(() => all.AddRange(Drivers([.. packaged, .. drivers, .. updates.Select(u => DriverIn(u.At, u.Title)).OfType<Driver>()])));
        return all;
    }

    // ---- Programs

    static List<Change> Programs(List<Setup> log, List<Listed> listed, List<Driver> drivers)
    {
        var found = new List<(Change C, string Version, string Maker)>();
        void Add(DateTime at, string kind, string name, string version, string maker, Listed? p, bool unsure = false) =>
            found.Add((new(at, kind, name, By(version, maker, unsure ? "Installed or updated" : ""), p?.Exe, p?.Folder, p?.DayOnly ?? false), version, maker));

        // Installers log every part they bring along. Windows lists the parts too, but hides them from people, and so does this.
        listed = listed.ConvertAll(p => p with { Name = Called(p.Name) });
        var shown = listed.Where(p => !p.Hidden).ToList();
        var parts = listed.Where(p => p.Hidden).Select(p => p.Name).Except(shown.Where(p => p.Msi).Select(p => p.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var logged = log.Where(s => !Internal().IsMatch(s.Name)).OrderBy(s => s.At).GroupBy(s => Called(s.Name), StringComparer.OrdinalIgnoreCase).Where(g => !parts.Contains(g.Key) || Shared().IsMatch(g.Key)).ToList();
        foreach (var g in logged)
        {
            var lines = g.ToList();
            var p = shown.Find(x => x.Name.Equals(g.Key, Any));
            string? had = null;
            for (int i = 0, end; i < lines.Count; i = end)
            {
                for (end = i + 1; end < lines.Count && lines[end].At - lines[end - 1].At < TimeSpan.FromHours(1); end++) ;
                var run = lines[i..end];
                var put = run.FindLast(s => !s.Removed);
                // An update puts the new version in and takes the old one out, in either order.
                var was = had ?? (run[0].Removed ? run[0] : run.Find(s => s.Removed && s.Version != put?.Version))?.Version;
                if (put == null || run[^1].Removed && run[^1].Version == put.Version) { Add(run[^1].At, "remove", g.Key, run[^1].Version, run[^1].Maker, null); had = null; continue; }
                if (put.Version != was) Add(put.At, was != null || p?.First < put.At.AddDays(-1) || p?.Seen < put.At.AddDays(-1) ? "update" : "install", g.Key, put.Version, put.Maker, p == null ? null : p with { DayOnly = false }); // the same version again is a repair
                had = put.Version;
            }
        }

        foreach (var p in shown)
        {
            var name = p.Name;
            if (p.Msi && logged.Any(g => g.Key.Equals(name, Any)) || found.Any(f => f.C.Name.Equals(name, Any) && (f.C.At - p.At).Duration() < TimeSpan.FromDays(1))) continue;
            // Every update writes its entry anew. Its folder and shortcut are from the day it came, unless its updates replace those too: then it was seen running before.
            var span = TimeSpan.FromHours(p.DayOnly ? 24 : 6);
            bool seen = p.Seen < (p.First ?? p.At).AddHours(-1), older = p.First < p.At - span;
            if (older && !seen && p.Sure) Add(p.First!.Value, "install", name, "", p.Maker, p);
            if (!older && !seen && p.Sure && p.First < p.At + span) Add(p.At, "install", name, p.Version, p.Maker, p);
            // A big Windows update writes most of the list anew within minutes.
            else if (p.Dated || listed.Where(x => !x.Dated && (x.At - p.At).Duration() < TimeSpan.FromMinutes(10)).ToList() is var same && (same.Count < listed.Count / 4 || same.DistinctBy(x => x.Maker).Count() <= 5))
                Add(p.At, "update", name, p.Version, p.Maker, p, !older && !seen);
        }

        var kept = new List<(Change C, string Version, string Maker)>();
        static bool Together((Change C, string, string Maker) a, (Change C, string, string Maker) b) => a.Maker == b.Maker && a.Maker != "" && (a.C.At - b.C.At).Duration() < TimeSpan.FromMinutes(10);
        // Same maker, version and moment: parts of one program. The one named after its maker, or else the shortest name, stands for them.
        foreach (var f in found.OrderBy(f => f.Maker != "" && f.C.Name.Contains(Short(f.Maker).Split(' ')[0], Any) ? 0 : 1).ThenBy(f => f.C.Name.Length))
            if (f.Version == "" || !kept.Any(k => k.Version == f.Version && Together(k, f))) kept.Add(f);
        // And so are many at once with versions of their own, as when a big suite goes.
        kept = kept.GroupBy(f => kept.FindIndex(k => k == f || k.C.Kind == f.C.Kind && !Shared().IsMatch(k.C.Name) && !Shared().IsMatch(f.C.Name) && Together(k, f)))
            .SelectMany(g => g.Count() < 4 ? g : g.Take(1).Select(f => f with { C = f.C with { Detail = $"{f.C.Detail}, with {g.Count() - 1} more parts" } })).ToList();
        drivers.AddRange(kept.Where(f => IsDriver(f)).Select(f => new Driver(f.C.At, f.C.Name, f.Version, f.Maker, f.C.Name.Contains("Graphics", Any) ? 0 : 2)));
        static bool IsDriver((Change C, string, string) f) => f.C.Kind != "remove" && (f.C.Name.EndsWith(" Driver", Any) || f.C.Name.EndsWith(" Drivers", Any));
        return [.. kept.Where(f => !IsDriver(f) && !Shared().IsMatch(f.C.Name)).Select(f => f.C),
            .. kept.Where(f => Shared().IsMatch(f.C.Name) && !kept.Any(k => !Shared().IsMatch(k.C.Name) && Together(k, f))).GroupBy(f => f.C.At.Date).Select(g => new Change(g.Max(f => f.C.At), g.All(f => f.C.Kind == "remove") ? "remove" : "update", "Parts other programs need",
                Few(g.Select(f => f.C.Name.Contains(".NET") || f.C.Name.Contains("Windows Desktop") ? "Microsoft .NET" : f.C.Name.Contains("Visual C++") ? "Microsoft Visual C++" : f.C.Name))))];
    }

    // "Example Tool 3.2.1 (x64 edition)" is Example Tool to a person.
    static string Called(string name) => Spaces().Replace(Extras().Replace(name, " "), " ").Trim(' ', '-', ',') is { Length: > 0 } s ? s : name;
    [GeneratedRegex(@"\([^)]*\)|\bv?\d+(\.\d+)+\S*|\b(x64|x86|64-bit|32-bit|version|uninstall)\b| - [a-z]{2}-[a-z]{2}$| Update \d+\b", RegexOptions.IgnoreCase)] private static partial Regex Extras();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    // "Example.Kit.Part.Manifest" or a bare id: a name for installers, not for people.
    [GeneratedRegex(@"^[a-z]\w*(\.\w+){2}|^\{", RegexOptions.IgnoreCase)] private static partial Regex Internal();
    [GeneratedRegex(@"^Microsoft (ASP)?\.NET\b|^Microsoft Windows Desktop|Visual C\+\+|Redistributable|WebView2|GameInput|\bRuntime\b|\bSDK$", RegexOptions.IgnoreCase)] private static partial Regex Shared();

    // "Example Parts, Inc." -> "Example Parts".
    static string Short(string maker) => Company().Replace(maker, "").Trim(' ', ',');
    [GeneratedRegex(@"[, ]+(Semiconductor )?(Inc|Corp|Corporation|Incorporated|Co|LLC|Ltd|Limited|GmbH)\b.*$", RegexOptions.IgnoreCase)] private static partial Regex Company();

    static string By(string version, string maker, string first = "")
    {
        var s = string.Join(", ", new[] { first, version == "" ? "" : "version " + version, maker == "" ? "" : "by " + maker }.Where(x => x != ""));
        return s == "" ? "" : char.ToUpperInvariant(s[0]) + s[1..];
    }

    // "One, Two, Three and 4 more"
    static string Few(IEnumerable<string> names)
    {
        var all = names.Distinct().ToList();
        return all.Count switch { 1 => all[0], <= 4 => $"{string.Join(", ", all[..^1])} and {all[^1]}", _ => $"{string.Join(", ", all[..3])} and {all.Count - 3} more" };
    }

    // Every program Windows lists, with the time its entry was last written.
    // shortcut: only Windows Installer logs a removal, other programs vanish from here without a word; keep the list between visits if that is missed.
    static List<Listed> Installed(DateTime from)
    {
        var found = new List<Listed>();
        var (links, seen) = (Shortcuts(), FirstSeen(from));
        var since = seen.Count > 0 ? seen.Values.Min() : DateTime.MaxValue;
        const string list = @"Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (root, path) in new[] { (Registry.LocalMachine, @"SOFTWARE\" + list), (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\" + list), (Registry.CurrentUser, @"Software\" + list) })
            Try(() =>
            {
                using var all = root.OpenSubKey(path);
                foreach (var key in all?.GetSubKeyNames() ?? [])
                    Try(() =>
                    {
                        using var k = all!.OpenSubKey(key)!;
                        string Text(string value) => (k.GetValue(value) as string)?.Trim() ?? "";
                        if (Text("DisplayName") is not { Length: > 0 } name || RegQueryInfoKeyW(k.Handle, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, out long written) != 0) return;
                        var at = DateTime.FromFileTime(written);
                        bool msi = k.GetValue("WindowsInstaller") is 1, day = DateTime.TryParseExact(Text("InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, 0, out var date), same = day && date == at.Date;
                        if (msi && day && !same) at = date; // Windows Installer keeps the date right, while the entry may be touched later
                        bool hidden = k.GetValue("SystemComponent") is 1 || Text("ParentKeyName") != "";
                        var p = new Listed(at, name, Text("DisplayVersion"), Text("Publisher"), hidden, msi, msi && day && !same, same);
                        if (!hidden && (msi || at >= from))
                        {
                            p = Placed(p, Text("InstallLocation"), Text("DisplayIcon"));
                            foreach (var link in new[] { Called(name), Path.GetFileNameWithoutExtension(p.Exe) })
                                if (link != null && links.TryGetValue(link, out var made)) p = p with { First = p.First < made ? p.First : made, Sure = true };
                            if (p.Exe != null) p = p with { Seen = seen.TryGetValue(p.Exe, out var first) ? first : null, Sure = p.Sure || since < (p.First ?? at).AddDays(-1) };
                            if (key.StartsWith("Steam App ")) p = p with { Sure = true }; // Steam writes these once
                        }
                        found.Add(p);
                    });
            });
        return found;
    }

    // Where a program lives and the file it runs, when its entry gives them.
    static Listed Placed(Listed p, string location, string icon)
    {
        icon = icon.Split(',')[0].Trim('"', ' ');
        var folder = location.Trim('"', ' ').TrimEnd('\\') is { Length: > 0 } l ? l : Path.GetDirectoryName(icon) ?? "";
        if (Path.GetFileName(folder) == p.Version) folder = Path.GetDirectoryName(folder) ?? ""; // a new one for every version
        // A drive, a folder many programs share, or the installer's own copy says nothing about this one.
        if (!Path.IsPathFullyQualified(folder) || folder.Length < 4 || folder.Contains('{') || InWindows(folder + "\\")
            || new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }.Any(f => Environment.GetFolderPath(f).Equals(folder, Any))) folder = "";
        if (folder == "") return p;
        var exe = icon.EndsWith(".exe", Any) && !Installer().IsMatch(Path.GetFileName(icon)) ? Path.GetFileName(icon)
            : new[] { p.Name, Called(p.Name), Called(p.Name).Replace(" ", "") }.Select(n => n + ".exe").FirstOrDefault(n => File.Exists(Path.Combine(folder, n)));
        return p with { Folder = folder, Exe = exe, First = Directory.Exists(folder) ? Directory.GetCreationTime(folder) : null };
    }
    [GeneratedRegex("setup|install|redist|^unins", RegexOptions.IgnoreCase)] private static partial Regex Installer();

    // The age of everything in the Start menu, by name.
    static Dictionary<string, DateTime> Shortcuts()
    {
        var found = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var menu in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            Try(() =>
            {
                foreach (var f in new DirectoryInfo(Environment.GetFolderPath(menu)).EnumerateFiles("*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                    if (Path.GetFileNameWithoutExtension(f.Name) is var name && (!found.TryGetValue(name, out var old) || f.CreationTime < old)) found[name] = f.CreationTime;
            });
        return found;
    }

    // When Sundial first recorded each program running, by file name.
    static Dictionary<string, DateTime> FirstSeen(DateTime from)
    {
        var found = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        Try(() =>
        {
            using var db = new SqliteConnection($"Data Source={Path.Combine(Data.Dir, "sundial.db")};Mode=ReadOnly;Pooling=False");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT name, MIN(hour_ms) FROM program_hours WHERE hour_ms >= $from GROUP BY name";
            cmd.Parameters.AddWithValue("$from", new DateTimeOffset(from.AddDays(-2)).ToUnixTimeMilliseconds());
            using var r = cmd.ExecuteReader();
            while (r.Read()) found[r.GetString(0)] = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)).LocalDateTime;
        });
        return found;
    }

    static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
    static bool InWindows(string path) => path.StartsWith(WindowsDir, Any);

    // ---- Crashes, and the PC going off

    // One entry for a program and a day. Both kinds in one: a program that freezes one time and closes the next has one problem.
    static List<Change> Crashes(List<Crash> crashes, Func<string, StoreApp> find) => crashes.GroupBy(c => (c.At.Date, c.Path.ToLowerInvariant())).Select(g =>
    {
        static string Times(int n) => n switch { 1 => "once", 2 => "twice", _ => $"{n} times" };
        int hung = g.Count(c => c.Hung), closed = g.Count() - hung;
        var path = g.First().Path;
        var (name, note) = Describe(path, find);
        var what = closed == 0 ? "Stopped responding" : hung == 0 ? "Closed by itself" : $"Closed by itself {Times(closed)} and stopped responding {Times(hung)}"; // Count says the rest
        return new Change(g.Max(c => c.At), "crash", name, what + (note == "" ? "" : $". {note}"), Path.GetFileName(path), Path.GetDirectoryName(path) is { Length: > 0 } dir ? dir : null, Count: g.Count());
    }).ToList();

    static (string Name, string Note) Describe(string path, Func<string, StoreApp> find)
    {
        var file = Path.GetFileName(path);
        if (Poses(path, f => File.Exists(WindowsDir + f) || File.Exists(WindowsDir + @"System32\" + f)))
            return (file, $"It is in {string.Join('\\', path.Split('\\')[..^1].TakeWhile(p => !p.StartsWith('{')).Take(2))}, so it is not the part of Windows with that name");
        if (PackageOf(path) is { } package) return (find(package).Name, "");
        string? about = null;
        Try(() => about = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim()); // it may be gone by now
        return (string.IsNullOrEmpty(about) ? Path.GetFileNameWithoutExtension(path) : about, InWindows(path) ? "It is a part of Windows" : "");
    }

    // A file with the name of a part of Windows, somewhere else: what it says about itself is not to be repeated. A Store app may well share one (Notepad).
    static bool Poses(string path, Func<string, bool> inWindows) => Path.IsPathFullyQualified(path) && !InWindows(path) && PackageOf(path) == null && inWindows(Path.GetFileName(path));

    // Windows notes the same stop in up to three places when it starts again, each once.
    static List<Change> Stops(List<Stop> notes)
    {
        var found = new List<List<Stop>>();
        foreach (var n in notes.OrderBy(n => n.At))
            if (found.LastOrDefault() is { } last && n.At - last[0].At < TimeSpan.FromMinutes(10) && last.All(l => l.Id != n.Id)) last.Add(n);
            else found.Add([n]);
        return found.Select(g => (At: g.Max(n => n.LastOn) is { } on && on < g[0].At ? on : g[0].At, Blue: g.Any(n => n.Blue))).Select(s => s.Blue
            ? new Change(s.At, "stop", "Blue screen", "Windows ran into a problem it could not get past and had to restart. Often a driver is behind it, sometimes a worn part")
            : new Change(s.At, "stop", "The PC went off without shutting down", "A power cut, a freeze or holding the power button can all do this")).ToList();
    }

    // The old-style note has the time the PC was last on attached: year, month, weekday, day, hour, minute, second, each in two bytes.
    static DateTime? LastOn(ReadOnlySpan<byte> note)
    {
        if (note.Length < 16) return null;
        var t = MemoryMarshal.Cast<byte, ushort>(note);
        return DateTime.TryParseExact($"{t[0]:0000}{t[1]:00}{t[3]:00}{t[4]:00}{t[5]:00}{t[6]:00}", "yyyyMMddHHmmss", CultureInfo.InvariantCulture, 0, out var at) ? at : null;
    }

    // ---- Windows Update and the Store

    // Titles are in the PC's language, but the numbers in them are the same everywhere.
    static List<Change> Windows(List<(DateTime At, string Title)> updates)
    {
        var found = new List<Change>();
        foreach (var (at, title) in updates)
        {
            // Every few hours, or once a month and gone again: virus lists, a cleaning tool that runs once, and the Windows Security app.
            if (Package(title) != null || DriverIn(at, title) != null || title.Contains("KB2267602") || title.Contains("KB890830") || title.Contains("KB5007651")) continue;
            var kb = Kb().Match(title).Value;
            var month = DateTime.TryParseExact(title.Split(' ')[0], "yyyy-MM", CultureInfo.InvariantCulture, 0, out var m) ? m.ToString("MMMM yyyy", CultureInfo.InvariantCulture) : "";
            var name = Spaces().Replace(TitleExtras().Replace(month == "" ? title : title[7..], " "), " ").Trim(' ', '-');
            if (!name.Contains("Windows") && !name.Contains(".NET") && !name.Contains("Microsoft")) name = "Windows " + (name.EndsWith("Update") ? name.ToLowerInvariant() : name);
            found.Add(new(at, "windows", name, string.Join(", ", new[] { month, kb }.Where(x => x != ""))));
        }
        // .NET comes along with Windows' own update, which is the one that matters.
        return found.Where(c => !c.Name.Contains(".NET") || !found.Any(o => !o.Name.Contains(".NET") && o.At.Date == c.At.Date)).ToList();
    }
    [GeneratedRegex(@"KB\d+")] private static partial Regex Kb();
    [GeneratedRegex(@"\([^)]*\)|\bKB\d+|^Update for | for x64-based Systems| - Current Channel", RegexOptions.IgnoreCase)] private static partial Regex TitleExtras();

    // "9ABCDEF12345-Maker.App" -> "Maker.App"
    static string? Package(string title) => title.IndexOf('-') is >= 12 and <= 14 and var dash && !title.Contains(' ') && title[..dash].All(char.IsAsciiLetterOrDigit) ? title[(dash + 1)..] : null;
    // C:\Program Files\WindowsApps\Maker.App_1.2.3.0_x64__abc\App.exe -> Maker.App
    static string? PackageOf(string path) => path.Split('\\') is var p && Array.FindIndex(p, x => x.Equals("WindowsApps", Any)) is >= 0 and var i && i + 1 < p.Length ? p[i + 1].Split('_')[0] : null;
    // Parts that apps share or Windows uses by itself; some come every other day.
    [GeneratedRegex(@"Runtime|Extension|\.TCUI|XboxIdentity|StorePurchase|WindowsStore|VCLibs|UI\.Xaml|NET\.Native|BingSearch|StartExperiences|CrossDevice|FeedbackHub|AppInstaller|LanguageExperience|SecHealth", RegexOptions.IgnoreCase)] private static partial Regex StorePart();

    // Microsoft's own apps come many at a time and make one line a day. Another maker's app is one somebody chose, so it gets its own.
    static List<Change> Store(List<(DateTime At, string Title)> updates, Func<string, StoreApp> find)
    {
        var found = new List<Change>();
        foreach (var day in updates.Select(u => (u.At, Name: Package(u.Title))).Where(u => u.Name != null && !StorePart().IsMatch(u.Name)).GroupBy(u => u.At.Date))
        {
            var own = day.Where(u => u.Name!.StartsWith("Microsoft", Any)).ToList();
            if (own.Count > 0) found.Add(new(own.Max(u => u.At), "update", "Microsoft Store apps", Few(own.Select(u => find(u.Name!).Name))));
            foreach (var g in day.Except(own).GroupBy(u => u.Name!, StringComparer.OrdinalIgnoreCase))
            {
                var (at, app) = (g.Max(u => u.At), find(g.Key));
                found.Add(new(at, (app.Since - at)?.Duration() < TimeSpan.FromHours(1) ? "install" : "update", app.Name, "From the Microsoft Store", null, app.Folder));
            }
        }
        return found;
    }

    // Looks up a Store app: its name in the PC's language, where it lives, and since when this user has it.
    static Func<string, StoreApp> StoreApps()
    {
        const string list = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
        string[]? all = null;
        var known = new Dictionary<string, StoreApp>(StringComparer.OrdinalIgnoreCase);
        return package =>
        {
            if (known.TryGetValue(package, out var app)) return app;
            app = new(Words().Replace(package[(package.LastIndexOf('.') + 1)..], " "), null, null);
            Try(() =>
            {
                using var packages = Registry.CurrentUser.OpenSubKey(list);
                if ((all ??= packages?.GetSubKeyNames() ?? []).LastOrDefault(k => k.StartsWith(package + "_", Any)) is not { } full) return;
                using var k = packages!.OpenSubKey(full)!;
                var (id, maker) = (full.Split('_')[0], full.Split('_')[^1]);
                var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", $"{id}_{maker}");
                app = new(Words().Replace(id[(id.LastIndexOf('.') + 1)..], " "), k.GetValue("PackageRootFolder") as string, Directory.Exists(data) ? Directory.GetCreationTime(data) : null);
                var name = k.GetValue("DisplayName") as string ?? "";
                if (name.StartsWith("ms-resource:"))
                {
                    var text = stackalloc char[256];
                    var where = name.StartsWith("ms-resource://") ? name : $"ms-resource://{id}/{(name.Contains('/') ? "" : "Resources/")}{name[12..].TrimStart('/')}";
                    name = SHLoadIndirectString($"@{{{full}?{where}}}", text, 256, 0) == 0 ? new string(text) : "";
                }
                if (name != "") app = app with { Name = name.Split(" - ")[0] }; // some add what they are for
            });
            return known[package] = app;
        };
    }
    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")] private static partial Regex Words();

    // ---- Drivers

    // One update shows up in several places and brings drivers for several devices: one entry, under its best name.
    static List<Change> Drivers(List<Driver> all)
    {
        var groups = new List<List<Driver>>();
        static string Maker(Driver d) => Short(d.Maker).Split(' ')[0];
        foreach (var d in all.OrderBy(d => d.At))
            if (groups.FindLast(g => g.Any(o => Maker(o).Equals(Maker(d), Any) && d.At - o.At < (o.Version == d.Version && d.Version != "" ? TimeSpan.FromDays(14) : TimeSpan.FromHours(1)))) is { } same) same.Add(d);
            else groups.Add([d]);
        var found = new List<Change>();
        // Many makers at once is a big Windows update, or the PC maker's own tool, going through every device.
        foreach (var hour in groups.GroupBy(g => groups.Find(o => g[0].At - o[0].At < TimeSpan.FromHours(1))))
            if (hour.Count() >= 4) found.Add(new(hour.Max(g => g[0].At), "driver", "Many drivers at once", $"From {Few(hour.Select(g => Short(g[0].Maker)))}. A big Windows update does this too"));
            else found.AddRange(hour.Select(g => g.MinBy(d => d.Rank)! is var best ? new Change(g[0].At, "driver", best.Name, By(best.Version, best.Maker)) : null!));
        return found;
    }

    // Windows Update's two ways to name one: "Maker - Net - 1.2.3" and "Maker Net Driver Update (1.2.3)".
    static Driver? DriverIn(DateTime at, string title)
    {
        var m = DriverTitle().Match(title);
        return m.Success ? new(at, $"{Short(m.Groups["maker"].Value)} {Word(m.Groups["kind"].Value)}driver", m.Groups["v"].Value, m.Groups["maker"].Value, 5) : null;
    }
    [GeneratedRegex(@"^(?<maker>.+?)( - (?<kind>[^-]+) - (.+ - )?(?<v>\d[\d.]+)| (?<kind>\S+) Driver Update \((?<v>[\d.]+)\))$")] private static partial Regex DriverTitle();

    static string Word(string kind) => kind.ToLowerInvariant() switch
    {
        "display" => "graphics ", "net" => "network ", "media" or "audioprocessingobject" or "audioendpoint" => "sound ", "system" => "chipset ", "bluetooth" => "Bluetooth ", "usb" or "usbdevice" => "USB ",
        "printer" => "printer ", "camera" or "image" => "camera ", "firmware" => "firmware ", "scsiadapter" or "hdc" or "diskdrive" => "storage ", "monitor" => "monitor ", _ => "",
    };

    // Devices that are there to touch: not the ones programs and Windows make up, which come and go all day.
    static bool IsReal(string device) => !device.StartsWith('{') && device.Split('\\')[0].ToUpperInvariant() is not ("ROOT" or "SWD" or "SW" or "HTREE" or "");

    // The log repeats a device's driver all the time. Only another version than before is news; the first one seen may have been there for years.
    static List<Sight> Moved(List<Sight> sights) => sights.Where(s => s.Maker is not ("" or "Microsoft")).GroupBy(s => s.Device, StringComparer.OrdinalIgnoreCase)
        .SelectMany(g => g.OrderBy(s => s.At).ToList() is var l ? l.Where((s, i) => i > 0 && s.Version != l[i - 1].Version) : []).ToList();

    // The log leaves some out, graphics cards above all, but each device knows when it first appeared and when its present driver went on.
    static List<Driver> Devices(DateTime from, List<Sight> moved)
    {
        var found = new List<Driver>();
        void Add(uint device, DateTime at, string version, string maker)
        {
            var kind = Text(device, new("a45c254e-df1c-4efd-8020-67d146a850e0"), 9);
            // A graphics card is known by its name. The hundred parts of a chipset are not.
            found.Add(new(at, kind == "System" ? $"{Short(maker)} chipset driver" : Text(device, new("b725f130-47ef-101a-a5f1-02608c9eebac"), 10), version, maker, kind switch { "Display" => 1, "System" => 4, _ => 3 }));
        }
        foreach (var s in moved.Where(s => s.At >= from)) if (CM_Locate_DevNodeW(out uint device, s.Device, 1 /* also when unplugged */) == 0) Add(device, s.At, s.Version, s.Maker);
        if (CM_Get_Device_ID_List_SizeW(out int length, 0, 0x100 /* present */) != 0) return found;
        var names = new char[length];
        fixed (char* p = names) if (CM_Get_Device_ID_ListW(0, p, length, 0x100) != 0) return found;
        Guid dates = new("83da6326-97a6-4088-9453-a1923f573b29"), driver = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6");
        foreach (var id in new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            if (IsReal(id) && CM_Locate_DevNodeW(out uint device, id, 0) == 0 && Date(device, dates, 100) is { } at && at >= from && Date(device, dates, 101) < at.AddDays(-1)
                && Text(device, driver, 9) is { } maker and not ("" or "Microsoft")) Add(device, at, Text(device, driver, 3), maker);
        return found;
    }

    static string Text(uint device, Guid set, uint id)
    {
        var text = stackalloc char[256];
        int size = 510;
        return CM_Get_DevNode_PropertyW(device, new(set, id), out _, text, ref size, 0) == 0 ? new string(text) : "";
    }
    static DateTime? Date(uint device, Guid set, uint id)
    {
        long time = 0;
        int size = 8;
        return CM_Get_DevNode_PropertyW(device, new(set, id), out _, &time, ref size, 0) == 0 ? DateTime.FromFileTime(time) : null;
    }

    // ---- Starting with Windows

    static List<Change> AtStartup()
    {
        var found = new List<Change>();
        List<StartupEntry> now = [];
        Try(() => now = Startup.Read());
        List<(StartupEntry Entry, DateTime Since)> off = [];
        foreach (var e in now.Where(e => !e.On))
            Try(() =>
            {
                using var marks = (e.Everyone ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\" + e.List);
                if (marks?.GetValue(e.Key) is byte[] { Length: 12 } mark && BitConverter.ToInt64(mark, 4) is > 0 and var time) off.Add((e, DateTime.FromFileTime(time)));
            });
        const string news = " now starts with Windows"; // how the agent words it
        Try(() =>
        {
            foreach (var a in Data.AlertHistory("startup"))
            {
                var name = a.Title.Replace(news, "");
                var e = now.Find(x => name.Equals(x.List == "StartupFolder" ? Path.GetFileNameWithoutExtension(x.Key) : x.Key, Any));
                // A program may write its entry again after it was turned off: Windows still doesn't start it.
                if (!off.Any(o => o.Entry == e && o.Since < a.Time)) found.Add(Of(a.Time, e, name, "Now starts with Windows"));
            }
        });
        foreach (var (e, since) in off) Try(() => found.Add(Of(since, e, e.Key, "No longer starts with Windows")));
        return found;
        static Change Of(DateTime at, StartupEntry? e, string name, string detail) => new(at, "startup", e == null ? name : Startup.Describe(e).Name, detail, Path.GetFileName(e?.Exe), Path.GetDirectoryName(e?.Exe));
    }

    // Self-check on invented records: what is merged, what is left out, and when "installed" may be said.
    public static bool Check()
    {
        var day = new DateTime(2026, 3, 10, 9, 0, 0);
        DateTime M(double minutes) => day.AddMinutes(minutes);
        const string acme = "Acme, Inc.";
        List<Driver> packaged = [];
        string Told(List<Setup> log, params List<Listed> listed) => string.Join("; ", Programs(log, listed, packaged).OrderBy(c => c.At).Select(c => $"{c.Kind} {c.Name}: {c.Detail}"));
        Setup In(double at, string version, string name = "Sketch") => new(M(at), false, $"{name} {version} (x64 edition)", version, acme);
        Setup Out(double at, string version, string name = "Sketch") => In(at, version, name) with { Removed = true };
        bool ok = Called("Sketch 3.2.1 (64-bit)") == "Sketch" && Called("Tool Kit version 1.0") == "Tool Kit" && Called("(1.2)") == "(1.2)" && Called("Pad 2021 - en-us") == "Pad 2021";

        // Windows Installer: out and in is an update whichever comes first, the same version again is a repair, and only what is gone at the end was removed.
        const string updated = "update Sketch: Version 1.3, by Acme, Inc.", installed = "install Sketch: Version 1.2, by Acme, Inc.";
        ok &= Told([Out(0, "1.2"), In(1, "1.3")]) == updated && Told([In(0, "1.3"), Out(1, "1.2")]) == updated && Told([In(0, "1.2")]) == installed
            && Told([In(0, "1.2"), In(3000, "1.2"), Out(6000, "1.2"), In(6001, "1.2")]) == installed && Told([In(0, "1.2"), In(3000, "1.3")]) == $"{installed}; {updated}"
            && Told([Out(0, "1.2"), In(5, "1.1"), Out(10, "1.1")]) == "remove Sketch: Version 1.1, by Acme, Inc.";
        // Its parts are left out, what many programs share makes one line, and a program and its helper of the same version are one.
        ok &= Told([In(0, "1.2"), In(0, "1.2", "Sketch Core"), In(0, "1.2", "Acme.Sketch.Part"), In(0, "1.2", "Sketch drivers")], new Listed(M(0), "Sketch Core 1.3 (x64 edition)", "1.3", acme, Hidden: true)) == installed
            && Told([Out(0, "1.1", "Acme Suite"), .. "ABCDE".Select((c, i) => Out(i, "2." + i, "Acme Suite " + c))]) == "remove Acme Suite: Version 1.1, by Acme, Inc., with 5 more parts"
            && Told([Out(0, "1.1", "Acme Suite"), Out(1, "2.0", "Acme Player")]) == "remove Acme Suite: Version 1.1, by Acme, Inc.; remove Acme Player: Version 2.0, by Acme, Inc."
            && Told([In(0, "14.1", "Example Visual C++ Redistributable"), In(5, "8.0", "Microsoft .NET Host"), In(6, "8.0", "Microsoft .NET Runtime")]) == "update Parts other programs need: Microsoft .NET and Microsoft Visual C++";

        // Windows' list: only something that shows it wasn't there before makes it an install.
        var p = new Listed(M(0), "Sketch 1.3", "1.3", acme, First: M(-2), Sure: true, Exe: "sketch.exe");
        const string fresh = "install Sketch: Version 1.3, by Acme, Inc.", unsure = "update Sketch: Installed or updated, version 1.3, by Acme, Inc.";
        ok &= Told([], p) == fresh && Told([], p with { Seen = M(-3000) }) == updated && Told([], p with { Sure = false }) == unsure && Told([], p with { First = null }) == unsure
            && Told([], p with { First = M(-9000) }) == $"install Sketch: By Acme, Inc.; {updated}" && Told([], p with { First = M(-9000), Sure = false }) == updated
            && Told([In(1, "1.3")], p) == fresh && Told([In(1, "1.3")], p with { Msi = true, At = M(9000) }) == fresh && Programs([In(1, "1.3")], [p], []) is [{ Exe: "sketch.exe" }];
        // A big Windows update writes the whole list again: that is no news, but a program with its own date is.
        List<Listed> all = [.. Enumerable.Range(0, 7).Select(i => p with { Name = "Tool " + (char)('A' + i), Maker = "Maker " + i, First = M(-90000), Sure = false })];
        ok &= Told([], [.. all]) == "" && Told([], [.. all, p with { Dated = true, First = M(-90000), Sure = false }]) == updated;

        // Crashes: one entry a day and program, and a file that borrows a Windows name is not taken for the real one.
        const string app = @"C:\Games\Racer\racer.exe";
        var crashes = Crashes([new(M(0), app, false), new(M(5), app.ToUpperInvariant(), false), new(M(9), app, true), new(M(1500), app, true)], _ => new("", null, null));
        ok &= crashes is [{ Count: 3, Detail: "Closed by itself twice and stopped responding once", Name: "racer", Folder: @"C:\Games\Racer" } c, { Count: 1, Detail: "Stopped responding" }] && c.At == M(9)
            && Poses(@"C:\Games\explorer.exe", _ => true) && !Poses(WindowsDir + "explorer.exe", _ => true) && !Poses(app, _ => false) && !Poses(@"C:\Program Files\WindowsApps\Acme.Pad_1.0_x64__abc\notepad.exe", _ => true);

        // Crashing on three days or more is one entry, the newest; anything less stays as it is.
        Change Fell(int daysAgo, string name, int times) => new(day.AddDays(-daysAgo), "crash", name, "Closed by itself once. It is a part of Windows", name + ".exe", Count: times);
        ok &= Fold([Fell(0, "A", 1), Fell(1, "B", 1), Fell(2, "A", 2), Fell(3, "B", 1), Fell(9, "A", 4)]) is [{ Name: "A", Count: 7, Detail: "On 3 days since 1 March. It is a part of Windows" }, { Name: "B", Count: 1 }, { Name: "B" }];

        // Off without shutting down: up to three notes for one time, told by when it went off, and two starts in a row stay two.
        ok &= Stops([new(M(0), 41), new(M(0.1), 6008, LastOn: M(-60)), new(M(5), 41), new(M(5.1), 6008)]) is [{ Name: "The PC went off without shutting down" } s0, { }] && s0.At == M(-60)
            && Stops([new(M(0), 41, true), new(M(1), 6008), new(M(2), 1001, true)]) is [{ Name: "Blue screen" }]
            && LastOn([0xEA, 7, 3, 0, 2, 0, 10, 0, 8, 0, 59, 0, 7, 0, 0, 0]) == new DateTime(2026, 3, 10, 8, 59, 7) && LastOn([]) == null && LastOn(new byte[16]) == null;

        // Windows Update: readable in any language, without what comes every day, and Store apps in one line a day.
        string Win(params string[] titles) => string.Join("; ", Windows([.. titles.Select(t => (day, t))]).Select(c => $"{c.Name}: {c.Detail}"));
        ok &= Win("2026-03 Security Update (KB5000001) (26300.1)", "2026-03 .NET Framework Security Update (KB5000002)", "Definitions - KB2267602 (Version 1.2)", "9ABCDEF12345-Acme.Pad", "Acme Net Driver Update (1.2)") == "Windows security update: March 2026, KB5000001"
            && Win("2026-03 Sicherheitsupdate (KB5000001)") == "Windows Sicherheitsupdate: March 2026, KB5000001" && Win("2026-03 .NET Framework Update (KB5000002)") == ".NET Framework Update: March 2026, KB5000002"
            && Win("2026-03 Cumulative Update for Windows 10 Version 22H2 for x64-based Systems (KB5000003)") == "Cumulative Update for Windows 10 Version 22H2: March 2026, KB5000003";
        var store = Store([(M(0), "9ABCDEF12345-Microsoft.Paper"), (M(1), "9ABCDEF12346-MICROSOFT.CLOCK"), (M(2), "9ABCDEF12347-Microsoft.Some.Runtime.2"), (M(3), "9ABCDEF12348-Acme.Pad"), (M(4), "9ABCDEF12348-Acme.Pad"), (M(5), "9ABCDEF12349-Acme.Player")],
            n => new(n.Split('.')[1], null, n == "Acme.Pad" ? M(2) : M(-9000)));
        ok &= string.Join("; ", store.Select(c => $"{c.Kind} {c.Name}: {c.Detail}")) == "update Microsoft Store apps: Paper and CLOCK; install Pad: From the Microsoft Store; update Player: From the Microsoft Store" && Few(["A", "B", "C", "D", "E", "A"]) == "A, B, C and 2 more";

        // Drivers: the same one in several places is one entry with the best name, and the log's repeats are nothing new.
        ok &= DriverIn(day, "Acme Corp. - Display - 32.0.15.1") is { Name: "Acme graphics driver", Version: "32.0.15.1" } d1 && DriverIn(day, "Acme, Inc. USBDevice Driver Update (5.0)") is { Name: "Acme USB driver", Version: "5.0" }
            && DriverIn(day, "2026-03 Security Update (KB5000001) (26300.1)") == null && IsReal(@"PCI\VEN_1") && !IsReal(@"ROOT\NET\0000") && !IsReal("{1}\\x")
            && Drivers([d1, new(M(3), "Acme GX 100", "32.0.15.1", "ACME", 1), new(M(9000), "Acme GX 100", "32.0.15.1", "ACME", 1), new(M(20), "Acme sound", "1.0", acme, 3), new(M(20), "Other lan", "1.0", "Other", 3)]) is [{ Name: "Acme GX 100" } g, { Name: "Other lan" }] && g.At == day
            && Drivers([.. "ABCDE".Select(m => new Driver(day, m + " lan", "1", m + " Corp", 3))]) is [{ Name: "Many drivers at once" }]
            && Moved([new(M(0), "PCI\\1", "1", "Acme"), new(M(1), "PCI\\1", "1", "Acme"), new(M(2), "PCI\\2", "1", "Acme"), new(M(3), "PCI\\1", "2", "Acme"), new(M(4), "PCI\\1", "2", "Acme"), new(M(4), "PCI\\3", "2", "Microsoft"), new(M(5), "PCI\\3", "3", "Microsoft")]) is [{ Version: "2" } moved] && moved.At == M(3);
        Told([new(day, false, "Acme Graphics Driver 617.1", "617.1", acme)]);
        return ok && packaged is [{ Name: "Acme Graphics Driver", Rank: 0 }];
    }

    [StructLayout(LayoutKind.Sequential)] readonly struct Key(Guid set, uint id) { readonly Guid _set = set; readonly uint _id = id; }
    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Get_Device_ID_List_SizeW(out int length, nint filter, uint flags);
    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Get_Device_ID_ListW(nint filter, char* buffer, int length, uint flags);
    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int CM_Locate_DevNodeW(out uint device, string id, uint flags);
    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Get_DevNode_PropertyW(uint device, in Key key, out uint type, void* buffer, ref int size, uint flags);
    [LibraryImport("advapi32.dll")] private static partial int RegQueryInfoKeyW(SafeRegistryHandle key, nint name, nint nameSize, nint reserved, nint keys, nint longestKey, nint longestClass, nint values, nint longestValue, nint largest, nint security, out long written);
    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int SHLoadIndirectString(string source, char* text, int size, nint reserved);
}
