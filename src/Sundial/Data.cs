using Microsoft.Data.Sqlite;

namespace Sundial.App;

public sealed record AppUsage(long Id, string Name, string? IconFile, TimeSpan Time, int? LimitMinutes, string Category = "Other", bool IsBrowser = false);
public sealed record SiteUsage(string Name, TimeSpan Time, string Category);
public sealed record AlertItem(DateTime Time, string Kind, string Title, string Detail);
public sealed record RangeData(double[] DayMinutes, List<AppUsage> Apps, Dictionary<long, double[]> AppDays, List<SiteUsage> Sites); // AppDays: minutes per day, by app id
// Also used for websites (no icon, no limit). Key: what a category choice is saved under.
public sealed record AppTotal(long Id, string Name, string? IconFile, TimeSpan Today, TimeSpan Week, TimeSpan All, DateTime LastUsed, int? LimitMinutes,
    string Key = "", string Category = "Other", bool IsBrowser = false, TimeSpan OpenToday = default, bool IsWindows = false, bool LimitVaries = false); // OpenToday: a window open, in front or not; IsWindows: Windows' own, never blocked
// The machine over a day, from the agent's 30 s samples. Points: 5-minute averages; peaks from the raw samples.
public sealed record SystemDay(List<SysPoint> Points, SysSummary? Cpu, SysSummary? Mem, SysSummary? Gpu);
public sealed record SysPoint(TimeSpan At, double Cpu, double Mem, double? Gpu); // At: since midnight
public sealed record ProgramUse(string Name, string? IconFile, string Exe, bool IsWindows, double CpuAvg, double CpuPeak, double MemAvg, long MemPeak,
    double GpuAvg = 0, double GpuPeak = 0);
public sealed record TempSensor(string Kind, string Name, double Latest, DateTime LatestAt, SysSummary Summary, List<(TimeSpan At, double C)> Points);
// How the time was spent, not just how much: switches between apps, the longest stretch in one app, the calmest hour.
public sealed record FocusStats(int Switches, double SwitchesPerHour, TimeSpan Longest, string? LongestApp, DateTime? LongestAt, int? BestHour);
// One minute: the app most in front (null: none), the site in it, and the averages of what was measured (null: nothing was).
public sealed record MinuteData(string? App, string? Site, double? Cpu, double? Mem, double? Gpu, double? CpuTemp, double? GpuTemp);
public sealed record SysSummary(double Average, double Peak, DateTime PeakAt);
// A limit as set: Minutes a day, or AltMinutes on AltDays (a bit per weekday, see LimitPlan).
public sealed record LimitSet(int Minutes, bool Block, int AltMinutes, int AltDays);
public sealed record HoursSet(int From, int To, int Days, DateTime OpenUntilUtc);
public sealed record RuleItem(long Id, string Kind, int Value, bool Enabled);
public sealed record DayData(TimeSpan Total, double[] HourMinutes, List<AppUsage> Apps, TimeSpan? Average, List<AlertItem> Alerts,
    DateTime? First = null, DateTime? Last = null, List<SiteUsage>? Sites = null, List<Stretch>? Timeline = null); // First/Last: when the day's screen time started and ended
// One app in front from Start to End (local), for the Day page's timeline.
public sealed record Stretch(DateTime Start, DateTime End, string App, string Category);

// Reads what the agent wrote. Read-only: the agent is the only writer.
public sealed record Goal(long Id, string Kind, string Target, int Minutes) // Kind: "category" (Target: its name) or "focus"
{
    public string Name => Kind == "focus" ? "Focus" : Target;
}

public sealed record Project(long Id, string Name, string Keywords); // Keywords: comma-separated, matched by the agent
public sealed record FocusSession(DateTime Start, TimeSpan Planned, TimeSpan Length, int Blocked, bool Running, List<long> Apps);

public static class Data
{
    // SUNDIAL_DATA points the dashboard at another folder: made-up data for screenshots, or a copy to try things on.
    public static readonly string Dir = Environment.GetEnvironmentVariable("SUNDIAL_DATA") is { Length: > 0 } other ? other
        : Package.DataDir;
    public static string IconDir => Path.Combine(Dir, "icons");

    public static DayData Load(DateTime day)
    {
        var dayStart = day.Date;
        var hours = new double[24];
        var perApp = new Dictionary<long, (string Name, string? Icon, double Ms, int? Limit, string Path)>();
        var perDay = new Dictionary<DateTime, double>(); // the 7 days before, for the average
        DateTime? first = null, last = null;
        var spans = new List<(DateTime Start, DateTime End, long Id, string Name, string Path)>();
        var dbPath = Path.Combine(Dir, "sundial.db");
        if (!File.Exists(dbPath)) return new DayData(TimeSpan.Zero, hours, [], null, []);

        using var db = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"""
            SELECT s.start_ms, s.end_ms, a.id, a.name, a.icon, {LimitPlan.Minutes(day)}, a.path LIKE '%\Sundial.exe', a.path
            FROM sessions s JOIN apps a ON a.id = s.app_id LEFT JOIN limits l ON l.app_id = a.id
            WHERE s.end_ms > $from AND s.start_ms < $to
            """;
        cmd.Parameters.AddWithValue("$from", Ms(dayStart.AddDays(-7)));
        cmd.Parameters.AddWithValue("$to", Ms(dayStart.AddDays(1)));

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var start = Local(r.GetInt64(0));
            var end = Local(r.GetInt64(1));

            var inDay = AddToHours(start, end, dayStart, hours);
            if (inDay > 0)
            {
                var s = start < dayStart ? dayStart : start;
                var e = Min(end, dayStart.AddDays(1));
                if (first == null || s < first) first = s;
                if (last == null || e > last) last = e;
            }
            // Time spent in Sundial itself (any copy of Sundial.exe) still counts as screen time, but never shows up in app lists.
            if (inDay > 0) // the timeline shows Sundial too: otherwise time spent in it reads as time away
                spans.Add((start < dayStart ? dayStart : start, Min(end, dayStart.AddDays(1)), r.GetInt64(2), r.GetString(3), r.GetString(7)));
            if (inDay > 0 && !r.GetBoolean(6))
            {
                var id = r.GetInt64(2);
                var prev = perApp.GetValueOrDefault(id, (r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), 0, r.IsDBNull(5) ? null : r.GetInt32(5), r.GetString(7)));
                perApp[id] = (prev.Name, prev.Icon, prev.Ms + inDay * 60_000, prev.Limit, prev.Path);
            }
            // Sessions before the chosen day feed the average (split at midnight only roughly: by start date).
            if (start < dayStart)
                perDay[start.Date] = perDay.GetValueOrDefault(start.Date) + (Min(end, dayStart) - start).TotalMilliseconds;
        }

        r.Close();
        var overrides = Overrides(db);
        var apps = perApp
            .Select(kv => new AppUsage(kv.Key, kv.Value.Name, kv.Value.Icon, TimeSpan.FromMilliseconds(kv.Value.Ms), kv.Value.Limit,
                Categories.ForApp(kv.Value.Path, kv.Value.Name, overrides), Sites.IsBrowser(kv.Value.Path)))
            .Where(a => a.Time >= TimeSpan.FromMinutes(1))
            .OrderByDescending(a => a.Time)
            .ToList();
        var total = TimeSpan.FromMinutes(hours.Sum());
        TimeSpan? avg = perDay.Count > 0 ? TimeSpan.FromMilliseconds(perDay.Values.Average()) : null;

        var alerts = new List<AlertItem>();
        cmd.CommandText = "SELECT time_ms, kind, title, detail FROM alerts WHERE time_ms >= $day AND time_ms < $to ORDER BY time_ms DESC";
        cmd.Parameters.AddWithValue("$day", Ms(dayStart));
        using (var a = cmd.ExecuteReader())
            while (a.Read()) alerts.Add(new AlertItem(Local(a.GetInt64(0)), a.GetString(1), a.GetString(2), a.GetString(3)));

        var timeline = Merge(spans.OrderBy(s => s.Start)
            .Select(s => new Stretch(s.Start, s.End, s.Name, Categories.ForApp(s.Path, s.Name, overrides))).ToList());
        return new DayData(total, hours, apps, avg, alerts, first, last, LoadSites(db, dayStart, 1, overrides), timeline);
    }

    // Back-to-back stretches of one app become one (the agent splits them when it saves); a real gap stays, so totals stay true.
    public static List<Stretch> Merge(List<Stretch> sorted)
    {
        var list = new List<Stretch>();
        foreach (var s in sorted)
        {
            if (list.Count > 0 && list[^1] is var last && last.App == s.App && s.Start - last.End <= TimeSpan.FromSeconds(5))
                list[^1] = last with { End = s.End > last.End ? s.End : last.End };
            else list.Add(s);
        }
        return list;
    }

    static string DbPath => Path.Combine(Dir, "sundial.db");

    static SqliteConnection? OpenRead()
    {
        if (!File.Exists(DbPath)) return null;
        var db = new SqliteConnection($"Data Source={DbPath};Mode=ReadOnly;Pooling=False");
        db.Open();
        return db;
    }

    // A copy of the whole database, safe while the agent writes (SQLite's online backup).
    public static void Backup(string file)
    {
        using var db = OpenRead() ?? throw new FileNotFoundException("No data yet.");
        using var to = new SqliteConnection($"Data Source={file};Pooling=False");
        db.BackupDatabase(to);
    }

    // Every app and website session as two CSV files, in local time, for a spreadsheet. Returns the files written.
    public static string[] Export(string folder)
    {
        using var db = OpenRead() ?? throw new FileNotFoundException("No data yet.");
        var stamp = DateTime.Now.ToString("yyyy-MM-dd", global::System.Globalization.CultureInfo.InvariantCulture);
        string apps = Path.Combine(folder, $"Sundial apps {stamp}.csv"), sites = Path.Combine(folder, $"Sundial websites {stamp}.csv");
        Write(db, apps, "App,Path", "SELECT a.name, a.path, s.start_ms, s.end_ms FROM sessions s JOIN apps a ON a.id = s.app_id ORDER BY s.start_ms");
        Write(db, sites, "Website", "SELECT w.name, s.start_ms, s.end_ms FROM site_sessions s JOIN sites w ON w.id = s.site_id ORDER BY s.start_ms");
        return [apps, sites];

        static void Write(SqliteConnection db, string file, string header, string sql)
        {
            using var w = new StreamWriter(file, false, new global::System.Text.UTF8Encoding(true)); // BOM: Excel reads non-English names right
            w.WriteLine(header + ",Start,End,Minutes");
            using var c = db.CreateCommand();
            c.CommandText = sql;
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                int n = r.FieldCount - 2; // text columns, then start and end
                DateTime start = Local(r.GetInt64(n)), end = Local(r.GetInt64(n + 1));
                w.WriteLine(string.Concat(Enumerable.Range(0, n).Select(i => Csv(r.GetString(i)) + ",")) + string.Create(global::System.Globalization.CultureInfo.InvariantCulture,
                    $"{start:yyyy-MM-dd HH:mm:ss},{end:yyyy-MM-dd HH:mm:ss},{(end - start).TotalMinutes:0.##}"));
            }
        }
    }

    public static string Csv(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    // Minutes per day for `days` days from `from`, and per-app time over the whole range.
    public static RangeData LoadRange(DateTime from, int days)
    {
        from = from.Date;
        var perDay = new double[days];
        var perApp = new Dictionary<long, (string Name, string? Icon, double Min, string Path)>();
        using var db = OpenRead();
        var appDays = new Dictionary<long, double[]>();
        if (db == null) return new RangeData(perDay, [], appDays, []);

        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT s.start_ms, s.end_ms, a.id, a.name, a.icon, a.path LIKE '%\Sundial.exe', a.path
            FROM sessions s JOIN apps a ON a.id = s.app_id
            WHERE s.end_ms > $from AND s.start_ms < $to
            """;
        cmd.Parameters.AddWithValue("$from", Ms(from));
        cmd.Parameters.AddWithValue("$to", Ms(from.AddDays(days)));
        var scratch = new double[24];
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            DateTime start = Local(r.GetInt64(0)), end = Local(r.GetInt64(1));
            double inRange = 0;
            var id = r.GetInt64(2);
            bool self = r.GetBoolean(5);
            for (int i = 0; i < days; i++)
            {
                var m = AddToHours(start, end, from.AddDays(i), scratch);
                perDay[i] += m;
                inRange += m;
                if (m > 0 && !self)
                {
                    if (!appDays.TryGetValue(id, out var row)) appDays[id] = row = new double[days];
                    row[i] += m;
                }
            }
            if (inRange > 0 && !self)
            {
                var prev = perApp.GetValueOrDefault(id, (r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), 0, r.GetString(6)));
                perApp[id] = (prev.Name, prev.Icon, prev.Min + inRange, prev.Path);
            }
        }
        r.Close();
        var overrides = Overrides(db);
        var apps = perApp.Select(kv => new AppUsage(kv.Key, kv.Value.Name, kv.Value.Icon, TimeSpan.FromMinutes(kv.Value.Min), null,
                Categories.ForApp(kv.Value.Path, kv.Value.Name, overrides), Sites.IsBrowser(kv.Value.Path)))
            .Where(a => a.Time >= TimeSpan.FromMinutes(1)).OrderByDescending(a => a.Time).ToList();
        return new RangeData(perDay, apps, appDays, LoadSites(db, from, days, overrides));
    }

    // Every app ever tracked (except Sundial), with today, the last 7 days and all time.
    public static List<AppTotal> AllApps()
    {
        var list = new List<AppTotal>();
        using var db = OpenRead();
        if (db == null) return list;
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"""
            SELECT a.id, a.name, a.icon, {LimitPlan.Minutes(DateTime.Today)}, a.path,
                   COALESCE(SUM(CASE WHEN s.end_ms > $today THEN s.end_ms - MAX(s.start_ms, $today) END), 0),
                   COALESCE(SUM(CASE WHEN s.end_ms > $week THEN s.end_ms - MAX(s.start_ms, $week) END), 0),
                   COALESCE(SUM(s.end_ms - s.start_ms), 0),
                   COALESCE(MAX(s.end_ms), 0),
                   (SELECT COALESCE(SUM(o.end_ms - MAX(o.start_ms, $today)), 0) FROM open_sessions o WHERE o.app_id = a.id AND o.end_ms > $today),
                   COALESCE(l.alt_days, 0) <> 0
            FROM apps a LEFT JOIN sessions s ON s.app_id = a.id LEFT JOIN limits l ON l.app_id = a.id
            WHERE a.path NOT LIKE '%\Sundial.exe'
            GROUP BY a.id
            ORDER BY 8 DESC
            """;
        cmd.Parameters.AddWithValue("$today", Ms(DateTime.Today));
        cmd.Parameters.AddWithValue("$week", Ms(DateTime.Today.AddDays(-6)));
        var overrides = Overrides(db);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string path = r.GetString(4), name = r.GetString(1);
            list.Add(new AppTotal(r.GetInt64(0), name, r.IsDBNull(2) ? null : r.GetString(2),
                TimeSpan.FromMilliseconds(r.GetInt64(5)), TimeSpan.FromMilliseconds(r.GetInt64(6)),
                TimeSpan.FromMilliseconds(r.GetInt64(7)), Local(r.GetInt64(8)), r.IsDBNull(3) ? null : r.GetInt32(3),
                Categories.AppKey(path), Categories.ForApp(path, name, overrides), Sites.IsBrowser(path), TimeSpan.FromMilliseconds(r.GetInt64(9)),
                path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\", StringComparison.OrdinalIgnoreCase), r.GetBoolean(10)));
        }
        return list;
    }

    // Every website seen in a browser, like AllApps.
    public static List<AppTotal> AllSites()
    {
        var list = new List<AppTotal>();
        try
        {
            using var db = OpenRead();
            if (db == null) return list;
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT t.id, t.name,
                       COALESCE(SUM(CASE WHEN s.end_ms > $today THEN s.end_ms - MAX(s.start_ms, $today) END), 0),
                       COALESCE(SUM(CASE WHEN s.end_ms > $week THEN s.end_ms - MAX(s.start_ms, $week) END), 0),
                       COALESCE(SUM(s.end_ms - s.start_ms), 0),
                       COALESCE(MAX(s.end_ms), 0)
                FROM sites t LEFT JOIN site_sessions s ON s.site_id = t.id
                GROUP BY t.id
                ORDER BY 5 DESC
                """;
            cmd.Parameters.AddWithValue("$today", Ms(DateTime.Today));
            cmd.Parameters.AddWithValue("$week", Ms(DateTime.Today.AddDays(-6)));
            var overrides = Overrides(db);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var name = r.GetString(1);
                list.Add(new AppTotal(r.GetInt64(0), name, null, TimeSpan.FromMilliseconds(r.GetInt64(2)), TimeSpan.FromMilliseconds(r.GetInt64(3)),
                    TimeSpan.FromMilliseconds(r.GetInt64(4)), Local(r.GetInt64(5)), null, Categories.SiteKey(name), Categories.ForSite(name, overrides)));
            }
        }
        catch (SqliteException) { } // older agent without the tables yet
        return list;
    }

    // Time per site over `days` days from `from`, busiest first.
    static List<SiteUsage> LoadSites(SqliteConnection db, DateTime from, int days, IReadOnlyDictionary<string, string> overrides)
    {
        var perSite = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT s.start_ms, s.end_ms, t.name FROM site_sessions s JOIN sites t ON t.id = s.site_id
                WHERE s.end_ms > $from AND s.start_ms < $to
                """;
            cmd.Parameters.AddWithValue("$from", Ms(from));
            cmd.Parameters.AddWithValue("$to", Ms(from.AddDays(days)));
            using var r = cmd.ExecuteReader();
            var scratch = new double[24];
            while (r.Read())
            {
                DateTime start = Local(r.GetInt64(0)), end = Local(r.GetInt64(1));
                double m = 0;
                for (int i = 0; i < days; i++) m += AddToHours(start, end, from.AddDays(i), scratch);
                perSite[r.GetString(2)] = perSite.GetValueOrDefault(r.GetString(2)) + m;
            }
        }
        catch (SqliteException) { return []; } // older agent without the tables yet
        return perSite.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value) // a 10-second visit still counts
            .Select(kv => new SiteUsage(kv.Key, TimeSpan.FromMinutes(kv.Value), Categories.ForSite(kv.Key, overrides)))
            .Where(s => s.Category != Categories.Hidden).ToList(); // hidden: its time stays with the browser
    }

    // Category choices made on the Apps page, by key ("app:<path>", "site:<name>").
    static Dictionary<string, string> Overrides(SqliteConnection db)
    {
        var d = new Dictionary<string, string>();
        try
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT key, category FROM categories";
            using var r = cmd.ExecuteReader();
            while (r.Read()) d[r.GetString(0)] = r.GetString(1);
        }
        catch (SqliteException) { } // older agent without the table yet
        LoadCustom(db);
        return d;
    }

    // The user's own categories and colors, so every page that names categories knows them.
    static void LoadCustom(SqliteConnection db)
    {
        var list = new List<(string, string)>();
        var colors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT name, color FROM custom_categories ORDER BY rowid";
            using (var r = cmd.ExecuteReader())
                while (r.Read()) list.Add((r.GetString(0), r.GetString(1)));
            cmd.CommandText = "SELECT name, color FROM category_colors";
            using (var r = cmd.ExecuteReader())
                while (r.Read()) colors[r.GetString(0)] = r.GetString(1);
        }
        catch (SqliteException) { } // older tables missing: what was read so far
        Categories.SetCustom(list, colors);
    }

    // Today's minutes, and whether other days differ.
    public static Dictionary<string, (int Minutes, bool Varies)> CategoryLimits()
    {
        var d = new Dictionary<string, (int, bool)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var db = OpenRead();
            if (db == null) return d;
            LoadCustom(db);
            using var cmd = db.CreateCommand();
            cmd.CommandText = $"SELECT name, {LimitPlan.Minutes(DateTime.Today)}, alt_days <> 0 FROM category_limits l";
            using var r = cmd.ExecuteReader();
            while (r.Read()) d[r.GetString(0)] = (r.GetInt32(1), r.GetBoolean(2));
        }
        catch (SqliteException) { } // older agent without the table yet
        return d;
    }

    const string CategoryTables = """
        CREATE TABLE IF NOT EXISTS custom_categories (name TEXT PRIMARY KEY COLLATE NOCASE, color TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS category_limits (name TEXT PRIMARY KEY COLLATE NOCASE, minutes INTEGER NOT NULL,
            alt_minutes INTEGER NOT NULL DEFAULT 0, alt_days INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS categories (key TEXT PRIMARY KEY, category TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS category_colors (name TEXT PRIMARY KEY COLLATE NOCASE, color TEXT NOT NULL);
        """;

    // The agent picks the change up within a minute.
    public static void SetCategoryLimit(string name, int? minutes, int altMinutes = 0, int altDays = 0) =>
        Write(CategoryTables + (minutes is null
            ? "DELETE FROM category_limits WHERE name = $n;"
            : "INSERT INTO category_limits (name, minutes, alt_minutes, alt_days) VALUES ($n, $m, $am, $ad) ON CONFLICT(name) DO UPDATE SET minutes = $m, alt_minutes = $am, alt_days = $ad;"),
            ("$n", name), ("$m", (object?)minutes ?? DBNull.Value), ("$am", altMinutes), ("$ad", altDays));

    public static void AddCategory(string name, string color) =>
        Write(CategoryTables + "INSERT INTO custom_categories (name, color) VALUES ($n, $c);", ("$n", name), ("$c", color));

    // A custom category keeps its apps, websites and limit under the new name (one transaction).
    public static void RenameCategory(string from, string to, string color) =>
        Write(CategoryTables + """
            BEGIN;
            UPDATE custom_categories SET name = $to, color = $c WHERE name = $from;
            UPDATE categories SET category = $to WHERE category = $from COLLATE NOCASE;
            UPDATE category_limits SET name = $to WHERE name = $from;
            COMMIT;
            """, ("$from", from), ("$to", to), ("$c", color));

    // A built-in category's color; null goes back to the default.
    public static void SetBuiltinColor(string name, string? color) =>
        Write(CategoryTables + (color is null
            ? "DELETE FROM category_colors WHERE name = $n;"
            : "INSERT INTO category_colors (name, color) VALUES ($n, $c) ON CONFLICT(name) DO UPDATE SET color = $c;"),
            ("$n", name), ("$c", (object?)color ?? DBNull.Value));

    // Its apps and websites go back to their usual category; its limit goes too.
    public static void DeleteCategory(string name) =>
        Write(CategoryTables + """
            DELETE FROM custom_categories WHERE name = $n;
            DELETE FROM category_limits WHERE name = $n;
            DELETE FROM categories WHERE category = $n COLLATE NOCASE;
            """, ("$n", name));

    // Back to the default category (or, for a hidden site, shown again).
    public static void ClearCategory(string key) => Write("DELETE FROM categories WHERE key = $k;", ("$k", key));

    public static void SetCategory(string key, string category) =>
        Write("""
            CREATE TABLE IF NOT EXISTS categories (key TEXT PRIMARY KEY, category TEXT NOT NULL);
            INSERT INTO categories (key, category) VALUES ($k, $c) ON CONFLICT(key) DO UPDATE SET category = $c;
            """, ("$k", key), ("$c", category));

    // Newest first. kind null = all kinds.
    public static List<AlertItem> AlertHistory(string? kind, int max = 500)
    {
        var list = new List<AlertItem>();
        using var db = OpenRead();
        if (db == null) return list;
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT time_ms, kind, title, detail FROM alerts WHERE $k IS NULL OR kind = $k ORDER BY time_ms DESC LIMIT $max";
        cmd.Parameters.AddWithValue("$k", (object?)kind ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$max", max);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new AlertItem(Local(r.GetInt64(0)), r.GetString(1), r.GetString(2), r.GetString(3)));
        return list;
    }

    public static List<RuleItem> Rules()
    {
        var list = new List<RuleItem>();
        try
        {
            using var db = OpenRead();
            if (db == null) return list;
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id, kind, value, enabled FROM rules ORDER BY id";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new RuleItem(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3) != 0));
        }
        catch (SqliteException) { } // older agent without the table yet
        return list;
    }

    const string RulesTable = "CREATE TABLE IF NOT EXISTS rules (id INTEGER PRIMARY KEY, kind TEXT NOT NULL, value INTEGER NOT NULL, enabled INTEGER NOT NULL DEFAULT 1);";

    public static void AddRule(string kind, int value) =>
        Write(RulesTable + "INSERT INTO rules (kind, value) VALUES ($k, $v);", ("$k", kind), ("$v", value));
    public static void SetRuleEnabled(long id, bool on) =>
        Write("UPDATE rules SET enabled = $e WHERE id = $id;", ("$e", on ? 1 : 0), ("$id", id));
    public static void SetRuleValue(long id, int value) =>
        Write("UPDATE rules SET value = $v, enabled = 1 WHERE id = $id;", ("$v", value), ("$id", id));
    public static void DeleteRule(long id) => Write("DELETE FROM rules WHERE id = $id;", ("$id", id));

    static void Write(string sql, params (string, object)[] args)
    {
        // ReadWrite, here and in SetSetting: only the agent makes the database. An empty one from here would have no tables, and would keep the download's history from coming along.
        using var db = new SqliteConnection($"Data Source={DbPath};Mode=ReadWrite;Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        cmd.ExecuteNonQuery();
    }

    public static Dictionary<string, string> Settings()
    {
        var d = new Dictionary<string, string>();
        try
        {
            using var db = OpenRead();
            if (db == null) return d;
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT key, value FROM settings";
            using var r = cmd.ExecuteReader();
            while (r.Read()) d[r.GetString(0)] = r.GetString(1);
        }
        catch (SqliteException) { } // older agent without the table yet: defaults
        return d;
    }

    // The agent picks the change up within a minute.
    public static void SetSetting(string key, string value)
    {
        using var db = new SqliteConnection($"Data Source={DbPath};Mode=ReadWrite;Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            INSERT INTO settings (key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v;
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    // The agent picks the change up within a minute.
    // block: once the time is up, the agent keeps the app minimized for the rest of the day.
    // altMinutes: the time on altDays instead (a bit per weekday, see LimitPlan).
    public static void SetLimit(long appId, int? minutes, bool block = false, int altMinutes = 0, int altDays = 0) =>
        Write(minutes is null ? "DELETE FROM limits WHERE app_id = $a"
            : """
              INSERT INTO limits (app_id, minutes, block, alt_minutes, alt_days) VALUES ($a, $m, $b, $am, $ad)
              ON CONFLICT(app_id) DO UPDATE SET minutes = $m, block = $b, alt_minutes = $am, alt_days = $ad
              """,
            ("$a", appId), ("$m", (object?)minutes ?? DBNull.Value), ("$b", block ? 1 : 0), ("$am", altMinutes), ("$ad", altDays));

    // The limit stays, it only notifies.
    public static void StopBlocking(long appId) => Write("UPDATE limits SET block = 0 WHERE app_id = $a", ("$a", appId));

    // The limit as it was set, for editing: one app's, or with category given, that category's.
    public static LimitSet? Limit(long appId, string? category = null)
    {
        try
        {
            using var db = OpenRead();
            if (db == null) return null;
            using var cmd = db.CreateCommand();
            cmd.CommandText = category == null ? "SELECT minutes, block, alt_minutes, alt_days FROM limits WHERE app_id = $k"
                : "SELECT minutes, 0, alt_minutes, alt_days FROM category_limits WHERE name = $k";
            cmd.Parameters.AddWithValue("$k", (object?)category ?? appId);
            using var r = cmd.ExecuteReader();
            return r.Read() ? new LimitSet(r.GetInt32(0), r.GetBoolean(1), r.GetInt32(2), r.GetInt32(3)) : null;
        }
        catch (SqliteException) { return null; } // no category table yet
    }

    // Hours when an app is blocked, by app id. The agent picks a change up within a minute.
    public static Dictionary<long, HoursSet> BlockHours()
    {
        var d = new Dictionary<long, HoursSet>();
        try
        {
            using var db = OpenRead();
            if (db == null) return d;
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT app_id, from_min, to_min, days, unblock_ms FROM block_hours";
            using var r = cmd.ExecuteReader();
            while (r.Read()) d[r.GetInt64(0)] = new HoursSet(r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)).UtcDateTime);
        }
        catch (SqliteException) { } // no table yet
        return d;
    }

    public static void SetBlockHours(long appId, int from, int to, int days) =>
        Write("INSERT OR REPLACE INTO block_hours (app_id, from_min, to_min, days) VALUES ($a, $f, $t, $d)", ("$a", appId), ("$f", from), ("$t", to), ("$d", days));

    public static void RemoveBlockHours(long appId) => Write("DELETE FROM block_hours WHERE app_id = $a", ("$a", appId));

    // Adds what newer versions need to an older database: the dashboard can open before the agent has.
    public static void Upgrade()
    {
        if (!File.Exists(DbPath)) return;
        foreach (var sql in LimitPlan.Upgrades) try { Write(sql); } catch (SqliteException) { } // already there
    }

    // The saved battery charge over a period, oldest first, and who was in front meanwhile.
    public static (List<BatteryPoint> Charge, List<(DateTime Start, DateTime End, string Name, string? Icon)> Sessions) BatteryHistory(DateTime from, DateTime to)
    {
        var charge = new List<BatteryPoint>();
        var sessions = new List<(DateTime, DateTime, string, string?)>();
        try
        {
            using var db = OpenRead();
            if (db == null) return (charge, sessions);
            using var cmd = db.CreateCommand();
            cmd.Parameters.AddWithValue("$from", Ms(from));
            cmd.Parameters.AddWithValue("$to", Ms(to));
            cmd.CommandText = "SELECT t_ms, percent, plugged FROM battery WHERE t_ms >= $from AND t_ms < $to ORDER BY t_ms";
            using (var r = cmd.ExecuteReader())
                while (r.Read()) charge.Add(new(Local(r.GetInt64(0)), r.GetInt32(1), r.GetBoolean(2)));
            if (charge.Count == 0) return (charge, sessions);
            cmd.CommandText = "SELECT s.start_ms, s.end_ms, a.name, a.icon FROM sessions s JOIN apps a ON a.id = s.app_id WHERE s.end_ms > $from AND s.start_ms < $to ORDER BY s.start_ms";
            using (var r = cmd.ExecuteReader())
                while (r.Read()) sessions.Add((Local(r.GetInt64(0)), Local(r.GetInt64(1)), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)));
        }
        catch (SqliteException) { } // no table yet
        return (charge, sessions);
    }

    // Apps whose limit blocks them, with when blocking is paused until (UTC; MinValue when not paused).
    public static Dictionary<long, DateTime> Blocking()
    {
        var d = new Dictionary<long, DateTime>();
        try
        {
            using var db = OpenRead();
            if (db == null) return d;
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT app_id, unblock_ms FROM limits WHERE block = 1";
            using var r = cmd.ExecuteReader();
            while (r.Read()) d[r.GetInt64(0)] = r.GetInt64(1) == 0 ? DateTime.MinValue : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)).UtcDateTime;
        }
        catch (SqliteException) { } // agent from before blocking
        return d;
    }

    // Pause an app's block until a time (UTC), or null to block again now. The agent reads it on its next check (5 s).
    // Focus sessions: the agent blocks the chosen apps until plan_ms has passed (or end_ms is set early) and counts what it blocked.
    const string FocusTable = """
        CREATE TABLE IF NOT EXISTS focus_sessions (id INTEGER PRIMARY KEY, start_ms INTEGER NOT NULL, plan_ms INTEGER NOT NULL,
            end_ms INTEGER, apps TEXT NOT NULL DEFAULT '', blocked INTEGER NOT NULL DEFAULT 0);
        """;

    public static void StartFocus(int minutes, IEnumerable<long> apps) =>
        Write(FocusTable + """
            UPDATE focus_sessions SET end_ms = $now WHERE end_ms IS NULL;
            INSERT INTO focus_sessions (start_ms, plan_ms, apps) VALUES ($now, $plan, $apps);
            """, ("$now", Ms(DateTime.Now)), ("$plan", minutes * 60_000L), ("$apps", string.Join(',', apps)));

    public static void EndFocus() =>
        Write(FocusTable + "UPDATE focus_sessions SET end_ms = $now WHERE end_ms IS NULL;", ("$now", Ms(DateTime.Now)));

    // Newest first. Length is how long it ran: the plan if it finished, less if ended early, so far if running.
    public static List<FocusSession> FocusHistory(int max = 20)
    {
        var list = new List<FocusSession>();
        try
        {
            using var db = OpenRead();
            if (db == null) return list;
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT start_ms, plan_ms, end_ms, blocked, apps FROM focus_sessions ORDER BY id DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$n", max);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var start = Local(r.GetInt64(0));
                var plan = TimeSpan.FromMilliseconds(r.GetInt64(1));
                bool open = r.IsDBNull(2), running = open && DateTime.Now < start + plan; // past its time: done, even before the agent closes it
                var end = open ? DateTime.Now : Local(r.GetInt64(2));
                var apps = r.GetString(4).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToList();
                list.Add(new FocusSession(start, plan, end - start > plan ? plan : end - start, r.GetInt32(3), running, apps));
            }
        }
        catch (SqliteException) { } // the agent hasn't made the table yet
        return list;
    }

    // Daily goals ("at least 3h of Productivity"). The agent notifies when one is reached.
    const string GoalsTable = """
        CREATE TABLE IF NOT EXISTS goals (id INTEGER PRIMARY KEY, kind TEXT NOT NULL, target TEXT NOT NULL DEFAULT '', minutes INTEGER NOT NULL);
        """;

    public static List<Goal> Goals()
    {
        var list = new List<Goal>();
        try
        {
            using var db = OpenRead();
            if (db == null) return list;
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id, kind, target, minutes FROM goals ORDER BY id";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new Goal(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3)));
        }
        catch (SqliteException) { } // the agent hasn't made the table yet
        return list;
    }

    public static void AddGoal(string kind, string target, int minutes) =>
        Write(GoalsTable + "INSERT INTO goals (kind, target, minutes) VALUES ($k, $t, $m);", ("$k", kind), ("$t", target), ("$m", minutes));
    public static void SetGoal(long id, int minutes) => Write("UPDATE goals SET minutes = $m WHERE id = $id;", ("$m", minutes), ("$id", id));
    public static void DeleteGoal(long id) => Write("DELETE FROM goals WHERE id = $id;", ("$id", id));

    // Minutes toward a goal on one day: a category's time split as on the Day page (browser time on a site counts for the site's category),
    // or focus-session time.
    public static double GoalDone(Goal g, DayData d, double focusMinutes) => g.Kind == "focus" ? focusMinutes
        : CategoryRules.Split(d.Apps.Select(a => (a.Category, a.Time.TotalMinutes, a.IsBrowser)), (d.Sites ?? []).Select(s => (s.Category, s.Time.TotalMinutes)))
            .GetValueOrDefault(g.Target);

    // Each goal's minutes on each of `days` days from `from` (oldest first).
    public static Dictionary<long, double[]> GoalHistory(List<Goal> goals, DateTime from, int days)
    {
        var result = goals.ToDictionary(g => g.Id, _ => new double[days]);
        if (goals.Count == 0) return result;
        var focus = FocusHistory(500);
        for (int i = 0; i < days; i++)
        {
            var day = from.Date.AddDays(i);
            if (day > DateTime.Today) break;
            var d = Load(day);
            var f = focus.Where(s => s.Start.Date == day).Sum(s => s.Length.TotalMinutes);
            foreach (var g in goals) result[g.Id][i] = GoalDone(g, d, f);
        }
        return result;
    }

    // Projects: the agent counts time toward one while a window whose title, app or site has one of its keywords is in front.
    const string ProjectsTable = """
        CREATE TABLE IF NOT EXISTS projects (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE, keywords TEXT NOT NULL DEFAULT '');
        """;

    public static List<Project> Projects()
    {
        var list = new List<Project>();
        try
        {
            using var db = OpenRead();
            if (db == null) return list;
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id, name, keywords FROM projects ORDER BY id";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new Project(r.GetInt64(0), r.GetString(1), r.GetString(2)));
        }
        catch (SqliteException) { } // the agent hasn't made the table yet
        return list;
    }

    // Keywords tidied to "a, b"; none given means the name itself.
    public static string Keywords(string text, string name) =>
        string.Join(", ", text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) is { Length: > 0 } k ? k : name.Trim();

    public static void AddProject(string name, string keywords) =>
        Write(ProjectsTable + "INSERT INTO projects (name, keywords) VALUES ($n, $k);", ("$n", name.Trim()), ("$k", Keywords(keywords, name)));
    public static void SetProjectKeywords(Project p, string keywords) =>
        Write("UPDATE projects SET keywords = $k WHERE id = $id;", ("$k", Keywords(keywords, p.Name)), ("$id", p.Id));
    public static void DeleteProject(long id) =>
        Write("DELETE FROM project_sessions WHERE project_id = $id; DELETE FROM projects WHERE id = $id;", ("$id", id));

    // Each project's minutes on each of `days` days from `from` (oldest first), split at midnight.
    public static Dictionary<long, double[]> ProjectDays(List<Project> projects, DateTime from, int days)
    {
        var result = projects.ToDictionary(p => p.Id, _ => new double[days]);
        if (projects.Count == 0) return result;
        from = from.Date;
        try
        {
            using var db = OpenRead();
            if (db == null) return result;
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT project_id, start_ms, end_ms FROM project_sessions WHERE end_ms > $from AND start_ms < $to";
            cmd.Parameters.AddWithValue("$from", Ms(from));
            cmd.Parameters.AddWithValue("$to", Ms(from.AddDays(days)));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!result.TryGetValue(r.GetInt64(0), out var mins)) continue; // a project removed since
                DateTime start = Local(r.GetInt64(1)), end = Local(r.GetInt64(2));
                for (int i = 0; i < days; i++)
                {
                    DateTime a = from.AddDays(i), b = a.AddDays(1);
                    if (end > a && start < b) mins[i] += ((end < b ? end : b) - (start > a ? start : a)).TotalMinutes;
                }
            }
        }
        catch (SqliteException) { } // the agent hasn't made the table yet
        return result;
    }

    public static void Unblock(long appId, DateTime? untilUtc) =>
        Write("UPDATE limits SET unblock_ms = $t WHERE app_id = $a; UPDATE block_hours SET unblock_ms = $t WHERE app_id = $a;",
            ("$t", untilUtc is { } u ? new DateTimeOffset(u, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0L), ("$a", appId));

    // Adds the part of [start, end) that falls on the day to the per-hour minutes; returns those minutes.
    public static double AddToHours(DateTime start, DateTime end, DateTime dayStart, double[] hours)
    {
        var dayEnd = dayStart.AddDays(1);
        if (start < dayStart) start = dayStart;
        if (end > dayEnd) end = dayEnd;
        double added = 0;
        while (start < end)
        {
            var hourEnd = start.Date.AddHours(start.Hour + 1);
            var stop = Min(hourEnd, end);
            var minutes = (stop - start).TotalMinutes;
            hours[start.Hour] += minutes;
            added += minutes;
            start = stop;
        }
        return added;
    }

    static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    public static SystemDay System(DateTime day) => System(day.Date, day.Date.AddDays(1));

    public static SystemDay System(DateTime from, DateTime to)
    {
        var raw = new List<(DateTime T, double Cpu, double Mem, double? Gpu)>();
        try
        {
            using var db = OpenRead();
            if (db != null)
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT t_ms, cpu, mem, gpu FROM system WHERE t_ms >= $from AND t_ms < $to ORDER BY t_ms";
                cmd.Parameters.AddWithValue("$from", Ms(from));
                cmd.Parameters.AddWithValue("$to", Ms(to));
                using var r = cmd.ExecuteReader();
                while (r.Read()) raw.Add((Local(r.GetInt64(0)), r.GetDouble(1), r.GetDouble(2), r.IsDBNull(3) ? null : r.GetDouble(3)));
            }
        }
        catch (SqliteException) { } // an agent from before system history: no table yet
        return SummarizeSystem(from, raw);
    }

    // What was recorded in one minute. Asked for one at a time as the line on the Day page moves, so a day is never held in memory.
    public static MinuteData Minute(DateTime minute)
    {
        var m = new MinuteData(null, null, null, null, null, null, null);
        try
        {
            using var db = OpenRead();
            if (db == null) return m;
            using var cmd = db.CreateCommand();
            // Nobody stays in one app for a whole day, so looking a day back for its start is enough.
            string Front(string what, string table, string names, string key) => $"""
                SELECT {what} FROM {table} s JOIN {names} n ON n.id = s.{key} WHERE s.start_ms < $to AND s.start_ms > $from - 86400000 AND s.end_ms > $from
                GROUP BY n.id ORDER BY SUM(MIN(s.end_ms, $to) - MAX(s.start_ms, $from)) DESC LIMIT 1;
                """;
            cmd.CommandText = Front("n.name, n.path", "sessions", "apps", "app_id") + Front("n.name", "site_sessions", "sites", "site_id") + """
                SELECT AVG(cpu), AVG(mem), AVG(gpu) FROM system WHERE t_ms >= $from AND t_ms < $to;
                SELECT MAX(CASE kind WHEN 'cpu' THEN c END), MAX(CASE kind WHEN 'gpu' THEN c END) FROM temps WHERE t_ms >= $from AND t_ms < $to;
                """;
            cmd.Parameters.AddWithValue("$from", Ms(minute));
            cmd.Parameters.AddWithValue("$to", Ms(minute.AddMinutes(1)));
            using var r = cmd.ExecuteReader();
            double? Num(int i) => r.IsDBNull(i) ? null : r.GetDouble(i);
            bool browser = false;
            if (r.Read()) (m, browser) = (m with { App = r.GetString(0) }, Sites.IsBrowser(r.GetString(1)));
            r.NextResult();
            if (r.Read() && browser) m = m with { Site = r.GetString(0) };
            r.NextResult();
            if (r.Read()) m = m with { Cpu = Num(0), Mem = Num(1), Gpu = Num(2) };
            r.NextResult();
            if (r.Read()) m = m with { CpuTemp = Num(0), GpuTemp = Num(1) };
            r.Close();
            if (m.Site != null && Categories.ForSite(m.Site, Overrides(db)) == Categories.Hidden) m = m with { Site = null };
        }
        catch (SqliteException) { } // a table that isn't there yet: what was read so far
        return m;
    }

    // Each temperature sensor over a period: latest reading, average and peak, 5-minute averages (At: since `from`).
    public static List<TempSensor> Temps(DateTime from, DateTime to)
    {
        var raw = new List<(string Kind, string Sensor, DateTime T, double C)>();
        try
        {
            using var db = OpenRead();
            if (db == null) return [];
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT kind, sensor, t_ms, c FROM temps WHERE t_ms >= $from AND t_ms < $to ORDER BY t_ms";
            cmd.Parameters.AddWithValue("$from", Ms(from));
            cmd.Parameters.AddWithValue("$to", Ms(to));
            using var r = cmd.ExecuteReader();
            while (r.Read()) raw.Add((r.GetString(0), r.GetString(1), Local(r.GetInt64(2)), r.GetDouble(3)));
        }
        catch (SqliteException) { return []; } // an agent from before temperatures: no table yet
        return SummarizeTemps(from, raw);
    }

    public static List<TempSensor> SummarizeTemps(DateTime from, List<(string Kind, string Sensor, DateTime T, double C)> raw) =>
        raw.GroupBy(s => (s.Kind, s.Sensor)).OrderBy(g => g.Key.Kind switch { "cpu" => 0, "gpu" => 1, _ => 2 }).ThenBy(g => g.Key.Sensor).Select(g =>
        {
            var peak = g.MaxBy(s => s.C);
            var last = g.Last();
            var points = g.GroupBy(s => (int)((s.T - from).TotalMinutes / 5))
                .Select(b => (TimeSpan.FromMinutes(b.Key * 5 + 2.5), b.Average(s => s.C))).ToList();
            return new TempSensor(g.Key.Kind, g.Key.Sensor, last.C, last.T, new SysSummary(g.Average(s => s.C), peak.C, peak.T), points);
        }).ToList();

    public static FocusStats Focus(DateTime from, DateTime to)
    {
        var list = new List<(string App, DateTime Start, DateTime End)>();
        using var db = OpenRead();
        if (db == null) return FocusOf(list);
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT a.name, s.start_ms, s.end_ms FROM sessions s JOIN apps a ON a.id = s.app_id
            WHERE s.end_ms > $from AND s.start_ms < $to AND a.path NOT LIKE '%\Sundial.exe' ORDER BY s.start_ms
            """;
        cmd.Parameters.AddWithValue("$from", Ms(from));
        cmd.Parameters.AddWithValue("$to", Ms(to));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            DateTime s = Local(r.GetInt64(1)), e = Local(r.GetInt64(2));
            list.Add((r.GetString(0), s < from ? from : s, e > to ? to : e));
        }
        return FocusOf(list);
    }

    // Sessions in time order. A gap of 2 minutes or less in the same app is still one stretch (a quick look at
    // something else that didn't register, a lock screen blink); a switch is moving to another app with no break
    // of 5 minutes or more between. Best hour: the hour of day with the fewest switches per hour used, with 30+ minutes in it.
    public static FocusStats FocusOf(List<(string App, DateTime Start, DateTime End)> sessions)
    {
        int switches = 0;
        TimeSpan longest = TimeSpan.Zero, active = TimeSpan.Zero;
        string? longestApp = null;
        DateTime? longestAt = null;
        var hourMinutes = new double[24];
        var hourSwitches = new int[24];
        string? app = null;
        DateTime stretchStart = default, lastEnd = default;
        void Close()
        {
            if (app != null && lastEnd - stretchStart > longest) { longest = lastEnd - stretchStart; longestApp = app; longestAt = stretchStart; }
        }
        foreach (var (a, s, e) in sessions)
        {
            if (e <= s) continue;
            active += e - s;
            for (var t = s; t < e;)
            {
                var next = t.Date.AddHours(t.Hour + 1);
                var end = next < e ? next : e;
                hourMinutes[t.Hour] += (end - t).TotalMinutes;
                t = end;
            }
            if (e - s < TimeSpan.FromSeconds(5)) continue; // a glance passing through (the taskbar, Alt+Tab) isn't a switch
            bool same = a == app && s - lastEnd <= TimeSpan.FromMinutes(2);
            if (!same)
            {
                if (app != null && a != app && s - lastEnd < TimeSpan.FromMinutes(5)) { switches++; hourSwitches[s.Hour]++; }
                Close();
                app = a;
                stretchStart = s;
            }
            if (e > lastEnd) lastEnd = e;
        }
        Close();
        int? best = null;
        double bestRate = double.MaxValue;
        for (int h = 0; h < 24; h++)
        {
            if (hourMinutes[h] < 30) continue;
            double rate = hourSwitches[h] / (hourMinutes[h] / 60);
            if (rate < bestRate) { bestRate = rate; best = h; }
        }
        return new FocusStats(switches, active.TotalHours > 0 ? switches / active.TotalHours : 0, longest, longestApp, longestAt, best);
    }

    // Windows' own processes, named so they read as what they are.
    static readonly Dictionary<string, string> WindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Memory Compression"] = "Memory Compression", ["System"] = "Windows kernel", ["vmmemWSL"] = "WSL virtual machine",
        ["vmmem"] = "Virtual machine", ["dwm.exe"] = "Desktop Window Manager", ["MsMpEng.exe"] = "Microsoft Defender",
        ["svchost.exe"] = "Windows services", ["explorer.exe"] = "Windows Explorer", ["csrss.exe"] = "Windows client runtime",
    };

    // CPU and memory per program over a period, from the agent's hourly totals. Averages are over the time the PC was
    // recorded, so a program open for half of it shows half its usual memory. Samples: how many 30 s samples that was.
    public static (List<ProgramUse> Programs, int Samples) Programs(DateTime from, DateTime to)
    {
        var list = new List<ProgramUse>();
        int samples = 0;
        try
        {
            using var db = OpenRead();
            if (db == null) return (list, 0);
            using (var c = db.CreateCommand())
            {
                c.CommandText = "SELECT COALESCE(SUM(n), 0) FROM program_samples WHERE hour_ms >= $from AND hour_ms < $to";
                c.Parameters.AddWithValue("$from", Ms(from));
                c.Parameters.AddWithValue("$to", Ms(to));
                samples = Convert.ToInt32(c.ExecuteScalar());
            }
            if (samples == 0) return (list, 0);
            // Apps Sundial knows, by exe file name: their own name and icon.
            var apps = new Dictionary<string, (string Name, string? Icon)>(StringComparer.OrdinalIgnoreCase);
            using (var c = db.CreateCommand())
            {
                c.CommandText = "SELECT path, name, icon FROM apps ORDER BY icon IS NULL";
                using var r = c.ExecuteReader();
                while (r.Read()) apps.TryAdd(Path.GetFileName(r.GetString(0)), (r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
            }
            using (var c = db.CreateCommand())
            {
                c.CommandText = """
                    SELECT name, SUM(cpu_sum), MAX(cpu_peak), SUM(mem_sum), MAX(mem_peak), SUM(gpu_sum), MAX(gpu_peak) FROM program_hours
                    WHERE hour_ms >= $from AND hour_ms < $to GROUP BY name
                    """;
                c.Parameters.AddWithValue("$from", Ms(from));
                c.Parameters.AddWithValue("$to", Ms(to));
                using var r = c.ExecuteReader();
                while (r.Read())
                {
                    var exe = r.GetString(0);
                    bool known = apps.TryGetValue(exe, out var app);
                    var name = known ? app.Name : WindowsNames.GetValueOrDefault(exe) ?? Path.GetFileNameWithoutExtension(exe);
                    list.Add(new ProgramUse(name, known ? app.Icon : null, exe, WindowsNames.ContainsKey(exe) && !known,
                        r.GetDouble(1) / samples, r.GetDouble(2), r.GetDouble(3) / samples, r.GetInt64(4), r.GetDouble(5) / samples, r.GetDouble(6)));
                }
            }
        }
        catch (SqliteException) { } // an agent from before program history: no table yet
        return (list, samples);
    }

    // How the PC ran on each day, for Shifts. Each day is asked for on its own, so SQLite does the counting and hands over a few rows, and a day
    // is a day when the clocks change. Memory and processor: the level while the PC is quiet, which says more about the PC than an
    // average, which says what was done with it. A day with less than an hour recorded says too little and is left out.
    public static List<DayStat> DayStats(DateTime from, DateTime to)
    {
        var days = new List<DayStat>();
        var temps = new List<(int Day, string Kind, string Sensor, int Load, int N, double Sum)>();
        try
        {
            using var db = OpenRead();
            if (db == null) return days;
            SqliteCommand Ask(string sql)
            {
                var c = db.CreateCommand();
                c.CommandText = sql;
                c.Parameters.Add("$from", SqliteType.Integer);
                c.Parameters.Add("$to", SqliteType.Integer);
                return c;
            }
            const string day = "t_ms >= $from AND t_ms < $to";
            using var count = Ask($"SELECT COUNT(*) FROM system WHERE {day}");
            using var mem = Ask($"SELECT mem FROM system WHERE {day} ORDER BY mem LIMIT 1 OFFSET $skip");
            using var cpu = Ask($"SELECT cpu FROM system WHERE {day} ORDER BY cpu LIMIT 1 OFFSET $skip");
            mem.Parameters.Add("$skip", SqliteType.Integer);
            cpu.Parameters.Add("$skip", SqliteType.Integer);
            using var samples = Ask("SELECT COALESCE(SUM(n), 0) FROM program_samples WHERE hour_ms >= $from AND hour_ms < $to");
            // Only what is there nearly all day: a game in the evening can't move the level the PC has while it is quiet.
            using var programs = Ask("""
                SELECT name, SUM(mem_sum), SUM(cpu_sum) FROM program_hours WHERE hour_ms >= $from AND hour_ms < $to
                GROUP BY name HAVING COUNT(*) * 4 > 3 * (SELECT COUNT(*) FROM program_samples WHERE hour_ms >= $from AND hour_ms < $to)
                """);
            // Load in steps of 5%, of the graphics card for its own temperature and of the processor for the rest. One reading in four will do:
            // heat changes slowly. CROSS JOIN keeps SQLite from starting with temps, which would read all of them.
            using var heat = Ask("""
                SELECT t.kind, t.sensor, MIN(CAST(20 * CASE t.kind WHEN 'gpu' THEN s.gpu ELSE s.cpu END AS INT), 19), COUNT(*), SUM(t.c)
                FROM system s CROSS JOIN temps t ON t.t_ms = s.t_ms WHERE s.t_ms >= $from AND s.t_ms < $to AND s.t_ms / 30000 % 4 = 0
                AND t.kind <> 'drive' AND (t.kind = 'cpu' OR s.gpu IS NOT NULL) GROUP BY 1, 2, 3
                """);
            for (var d = from.Date; d < to; d = d.AddDays(1))
            {
                foreach (var c in new[] { count, mem, cpu, samples, programs, heat }) (c.Parameters["$from"].Value, c.Parameters["$to"].Value) = (Ms(d), Ms(d.AddDays(1)));
                int n = Convert.ToInt32(count.ExecuteScalar());
                if (n < 120) continue;
                (mem.Parameters["$skip"].Value, cpu.Parameters["$skip"].Value) = (n / 4, n / 10);
                double quietMem = (double)mem.ExecuteScalar()!, quietCpu = (double)cpu.ExecuteScalar()!, over = Math.Max(1, Convert.ToDouble(samples.ExecuteScalar()));
                var use = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase);
                using (var r = programs.ExecuteReader()) while (r.Read()) use[r.GetString(0)] = (r.GetDouble(1) / over, r.GetDouble(2) / over);
                using (var r = heat.ExecuteReader()) while (r.Read()) temps.Add((days.Count, r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetDouble(4)));
                days.Add(new(d, n, quietMem, quietCpu, null, null, use));
            }
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 1) { } // no such table: nothing recorded yet. Anything else is for the page to tell.
        // One sensor of each kind, the one read most: two can't be put in one line.
        Dictionary<int, double> Level(string kind) => Shifts.SameLoad(temps.Where(t => t.Kind == kind).GroupBy(t => t.Sensor).MaxBy(g => g.Sum(t => t.N))?.Select(t => (t.Day, t.Load, t.N, t.Sum)).ToList() ?? []);
        Dictionary<int, double> gpuTemp = Level("gpu"), cpuTemp = Level("cpu");
        return days.Select((d, i) => d with { GpuTemp = gpuTemp.TryGetValue(i, out var g) ? g : null, CpuTemp = cpuTemp.TryGetValue(i, out var c) ? c : null }).ToList();
    }

    public static SystemDay SummarizeSystem(DateTime day, List<(DateTime T, double Cpu, double Mem, double? Gpu)> raw)
    {
        var points = raw.GroupBy(s => (int)((s.T - day.Date).TotalMinutes / 5))
            .Select(g => new SysPoint(TimeSpan.FromMinutes(g.Key * 5 + 2.5), g.Average(s => s.Cpu), g.Average(s => s.Mem),
                g.Any(s => s.Gpu != null) ? g.Where(s => s.Gpu != null).Average(s => s.Gpu!.Value) : null))
            .ToList();
        SysSummary? Sum(IEnumerable<(DateTime T, double V)> values)
        {
            var list = values.ToList();
            if (list.Count == 0) return null;
            var peak = list.MaxBy(v => v.V);
            return new SysSummary(list.Average(v => v.V), peak.V, peak.T);
        }
        return new SystemDay(points, Sum(raw.Select(s => (s.T, s.Cpu))), Sum(raw.Select(s => (s.T, s.Mem))),
            Sum(raw.Where(s => s.Gpu != null).Select(s => (s.T, s.Gpu!.Value))));
    }

    static long Ms(DateTime local) => new DateTimeOffset(local).ToUnixTimeMilliseconds();
    static DateTime Local(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
}
