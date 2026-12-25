using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Sundial.Agent;

// Local SQLite file. Times are stored as UTC unix milliseconds.
public sealed class Store : IDisposable
{
    readonly SqliteConnection _db;
    readonly Func<string, (string Name, string? Icon)> _describe;
    readonly Dictionary<string, long> _appIds = new(StringComparer.OrdinalIgnoreCase);

    public Store(string path, Func<string, (string Name, string? Icon)> describe)
    {
        _describe = describe;
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("""
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            CREATE TABLE IF NOT EXISTS apps (
                id    INTEGER PRIMARY KEY,
                path  TEXT NOT NULL UNIQUE COLLATE NOCASE,
                name  TEXT NOT NULL,
                icon  TEXT
            );
            CREATE TABLE IF NOT EXISTS sessions (
                id       INTEGER PRIMARY KEY,
                app_id   INTEGER NOT NULL REFERENCES apps(id),
                start_ms INTEGER NOT NULL,
                end_ms   INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS sessions_start ON sessions(start_ms);
            CREATE INDEX IF NOT EXISTS sessions_app_end ON sessions(app_id, end_ms);
            CREATE TABLE IF NOT EXISTS limits (
                app_id  INTEGER PRIMARY KEY REFERENCES apps(id),
                minutes INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS alerts (
                id      INTEGER PRIMARY KEY,
                time_ms INTEGER NOT NULL,
                kind    TEXT NOT NULL,
                title   TEXT NOT NULL,
                detail  TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS rules (
                id      INTEGER PRIMARY KEY,
                kind    TEXT NOT NULL,
                value   INTEGER NOT NULL,
                enabled INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE IF NOT EXISTS settings (
                key   TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS sites (
                id    INTEGER PRIMARY KEY,
                name  TEXT NOT NULL UNIQUE COLLATE NOCASE
            );
            CREATE TABLE IF NOT EXISTS site_sessions (
                id       INTEGER PRIMARY KEY,
                site_id  INTEGER NOT NULL REFERENCES sites(id),
                start_ms INTEGER NOT NULL,
                end_ms   INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS site_sessions_start ON site_sessions(start_ms);
            CREATE TABLE IF NOT EXISTS categories (
                key      TEXT PRIMARY KEY,
                category TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS custom_categories (
                name  TEXT PRIMARY KEY COLLATE NOCASE,
                color TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS category_limits (
                name    TEXT PRIMARY KEY COLLATE NOCASE,
                minutes INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS open_sessions (
                id       INTEGER PRIMARY KEY,
                app_id   INTEGER NOT NULL REFERENCES apps(id),
                start_ms INTEGER NOT NULL,
                end_ms   INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS open_sessions_end ON open_sessions(end_ms);
            CREATE TABLE IF NOT EXISTS system (
                t_ms INTEGER PRIMARY KEY,
                cpu  REAL NOT NULL,
                mem  REAL NOT NULL,
                gpu  REAL
            );
            CREATE TABLE IF NOT EXISTS program_hours (
                hour_ms  INTEGER NOT NULL,
                name     TEXT NOT NULL COLLATE NOCASE,
                cpu_sum  REAL NOT NULL,
                cpu_peak REAL NOT NULL,
                mem_sum  REAL NOT NULL,
                mem_peak INTEGER NOT NULL,
                gpu_sum  REAL NOT NULL DEFAULT 0,
                gpu_peak REAL NOT NULL DEFAULT 0,
                PRIMARY KEY (hour_ms, name)
            );
            CREATE TABLE IF NOT EXISTS temps (
                t_ms   INTEGER NOT NULL,
                kind   TEXT NOT NULL,
                sensor TEXT NOT NULL,
                c      REAL NOT NULL,
                PRIMARY KEY (t_ms, sensor)
            );
            CREATE TABLE IF NOT EXISTS program_samples (
                hour_ms INTEGER PRIMARY KEY,
                n       INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS baselines (
                name    TEXT PRIMARY KEY,
                mem     REAL NOT NULL,
                samples INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS focus_sessions (
                id       INTEGER PRIMARY KEY,
                start_ms INTEGER NOT NULL,
                plan_ms  INTEGER NOT NULL,
                end_ms   INTEGER,
                apps     TEXT NOT NULL DEFAULT '',
                blocked  INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS goals (
                id      INTEGER PRIMARY KEY,
                kind    TEXT NOT NULL,             -- "category" or "focus"
                target  TEXT NOT NULL DEFAULT '',  -- the category's name
                minutes INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS projects (
                id       INTEGER PRIMARY KEY,
                name     TEXT NOT NULL UNIQUE COLLATE NOCASE,
                keywords TEXT NOT NULL DEFAULT ''  -- comma-separated, matched in window titles, app names and sites
            );
            CREATE TABLE IF NOT EXISTS project_sessions (
                id         INTEGER PRIMARY KEY,
                project_id INTEGER NOT NULL,  -- no foreign key: time for a project removed in the last minute is dropped quietly by readers
                start_ms   INTEGER NOT NULL,
                end_ms     INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS project_sessions_start ON project_sessions(start_ms);
            """);
        _db.DefaultTimeout = 5; // the dashboard may briefly hold the write lock while saving a limit
        try { Exec("ALTER TABLE limits ADD COLUMN block INTEGER NOT NULL DEFAULT 0"); } catch (SqliteException) { } // 1 = block the app once its time is up
        try { Exec("ALTER TABLE limits ADD COLUMN unblock_ms INTEGER NOT NULL DEFAULT 0"); } catch (SqliteException) { } // blocking paused until this time (UTC ms)
        foreach (var sql in LimitPlan.Upgrades) try { Exec(sql); } catch (SqliteException) { } // already there
        MergeVersions();
        // Tables from before GPU per program: add the columns.
        try { Exec("ALTER TABLE program_hours ADD COLUMN gpu_sum REAL NOT NULL DEFAULT 0; ALTER TABLE program_hours ADD COLUMN gpu_peak REAL NOT NULL DEFAULT 0;"); }
        catch (SqliteException) { } // already there
        // Program totals from the first build had no sample counts, so they can't be averaged: start that history over, once.
        if (Scalar("SELECT COUNT(*) FROM settings WHERE key = 'program_history' AND value = '2'") == 0)
            Exec("""
                DELETE FROM program_hours; DELETE FROM program_samples;
                INSERT OR REPLACE INTO settings (key, value) VALUES ('program_history', '2');
                """);
    }

    // Store apps and self-updating apps live in versioned folders (Claude_18.35363.2.0_x64__..., Discord\app-1.0.9271):
    // ignore the version so an update stays the same app. Only folders change; the exe name is kept.
    public static string Key(string path)
    {
        var dir = Path.GetDirectoryName(path);
        return string.IsNullOrEmpty(dir) ? path : Path.Combine(Regex.Replace(dir, @"\d+(\.\d+)+", "*"), Path.GetFileName(path));
    }

    // Apps saved before Key existed: rename them to their key, folding versions of one app into a single row.
    void MergeVersions()
    {
        var rows = new List<(long Id, string Path)>();
        using (var c = Cmd("SELECT id, path FROM apps", []))
        using (var r = c.ExecuteReader())
            while (r.Read()) rows.Add((r.GetInt64(0), r.GetString(1)));

        using var tx = _db.BeginTransaction();
        foreach (var (id, path) in rows)
        {
            var key = Key(path);
            if (key == path) continue;
            var target = Scalar("SELECT COALESCE((SELECT id FROM apps WHERE path = $k), -1)", ("$k", key));
            if (target < 0) { Exec("UPDATE apps SET path = $k WHERE id = $id", ("$k", key), ("$id", id)); continue; }
            Exec("UPDATE sessions SET app_id = $t WHERE app_id = $id", ("$t", target), ("$id", id));
            Exec("INSERT OR IGNORE INTO limits (app_id, minutes, block, alt_minutes, alt_days) SELECT $t, minutes, block, alt_minutes, alt_days FROM limits WHERE app_id = $id", ("$t", target), ("$id", id));
            Exec("DELETE FROM limits WHERE app_id = $id", ("$id", id));
            Exec("UPDATE OR IGNORE block_hours SET app_id = $t WHERE app_id = $id; DELETE FROM block_hours WHERE app_id = $id", ("$t", target), ("$id", id));
            Exec("DELETE FROM apps WHERE id = $id", ("$id", id));
        }
        tx.Commit();
    }

    public void Save(IReadOnlyList<Session> sessions) => Save(sessions, "sessions", "app_id", AppId, _apps);
    // Sessions.App holds the site name here.
    public void SaveSites(IReadOnlyList<Session> sessions) => Save(sessions, "site_sessions", "site_id", SiteId, _sites);
    // Sessions.App holds the project's id here.
    public void SaveProjects(IReadOnlyList<Session> sessions) => Save(sessions, "project_sessions", "project_id", long.Parse, _projects);

    // Last written row, so a session that continues across saves extends that row instead of adding one.
    sealed class Tail { public long Row = -1, Owner = -1, End = -1; }
    readonly Tail _apps = new(), _sites = new(), _projects = new();
    readonly Dictionary<string, long> _siteIds = new(StringComparer.OrdinalIgnoreCase);

    void Save(IReadOnlyList<Session> sessions, string table, string column, Func<string, long> idOf, Tail last)
    {
        if (sessions.Count == 0) return;
        using var tx = _db.BeginTransaction();
        try
        {
            foreach (var s in sessions)
            {
                long owner = idOf(s.App), start = Ms(s.Start), end = Ms(s.End);
                if (owner == last.Owner && start == last.End)
                {
                    Exec($"UPDATE {table} SET end_ms = $e WHERE id = $id", ("$e", end), ("$id", last.Row));
                }
                else
                {
                    last.Row = Scalar($"INSERT INTO {table} ({column}, start_ms, end_ms) VALUES ($a, $s, $e) RETURNING id",
                        ("$a", owner), ("$s", start), ("$e", end));
                    last.Owner = owner;
                }
                last.End = end;
            }
            tx.Commit();
        }
        catch
        {
            // The transaction rolls back, so forget ids that may no longer exist.
            _appIds.Clear();
            _siteIds.Clear();
            last.Row = last.Owner = last.End = -1;
            throw;
        }
    }

    long SiteId(string name)
    {
        if (_siteIds.TryGetValue(name, out var id)) return id;
        return _siteIds[name] = Scalar("INSERT INTO sites (name) VALUES ($n) ON CONFLICT(name) DO UPDATE SET name = name RETURNING id", ("$n", name));
    }

    // Apps with a window open, sampled now and then: each stretch is one row, extended while the app stays open.
    // A sample more than `gap` after the last one starts a new row, so time the agent wasn't running isn't counted.
    readonly Dictionary<long, (long Row, long End)> _open = new();

    public void SaveOpen(IEnumerable<string> apps, DateTime now, TimeSpan gap)
    {
        long t = Ms(now);
        var seen = new Dictionary<long, (long, long)>();
        using var tx = _db.BeginTransaction();
        try
        {
            foreach (var path in apps)
            {
                long id = AppId(path);
                if (seen.ContainsKey(id)) continue;
                if (_open.TryGetValue(id, out var o) && t - o.End <= (long)gap.TotalMilliseconds)
                {
                    Exec("UPDATE open_sessions SET end_ms = $e WHERE id = $id", ("$e", t), ("$id", o.Row));
                    seen[id] = (o.Row, t);
                }
                else
                    seen[id] = (Scalar("INSERT INTO open_sessions (app_id, start_ms, end_ms) VALUES ($a, $t, $t) RETURNING id", ("$a", id), ("$t", t)), t);
            }
            tx.Commit();
        }
        catch
        {
            _appIds.Clear();
            _open.Clear();
            throw;
        }
        _open.Clear();
        foreach (var kv in seen) _open[kv.Key] = kv.Value;
    }

    // Apps seen before, by exe file name, so a running process can be matched to its app even with no window
    // (closed to the tray). Windows' own parts are left out: explorer.exe and friends are always running.
    // shortcut: two apps with the same exe name are ambiguous and skipped; upgrade by reading each process's full path.
    public Dictionary<string, string> AppsByExe()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\";
        var all = new List<string>();
        using (var c = Cmd("SELECT path FROM apps", []))
        using (var r = c.ExecuteReader())
            while (r.Read()) all.Add(r.GetString(0));
        return all.Where(p => !p.StartsWith(windows, StringComparison.OrdinalIgnoreCase))
            .GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1 && g.Key.Length > 0)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
    }

    // Machine-wide CPU, memory and GPU (0..1; GPU null if the driver has no counters), for the Day tab's history.
    public void SaveSystem(DateTime now, double cpu, double mem, double? gpu) =>
        Exec("INSERT OR REPLACE INTO system (t_ms, cpu, mem, gpu) VALUES ($t, $c, $m, $g)",
            ("$t", Ms(now)), ("$c", cpu), ("$m", mem), ("$g", gpu is { } g ? (object)g : DBNull.Value));

    // Each program's CPU and memory, added into hourly totals: an average is the sum over the hour divided by the
    // samples taken that hour (program_samples), so a program that was closed counts as 0 for those samples.
    // Tiny programs are skipped to keep it small.
    public void SaveProgramHour(DateTime now, IEnumerable<(string Name, double Cpu, long Mem)> programs, IReadOnlyDictionary<string, double>? gpu = null)
    {
        long hour = Ms(new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc));
        using var tx = _db.BeginTransaction();
        Exec("INSERT INTO program_samples (hour_ms, n) VALUES ($h, 1) ON CONFLICT (hour_ms) DO UPDATE SET n = n + 1", ("$h", hour));
        foreach (var (name, cpu, mem) in programs)
        {
            double g = gpu?.GetValueOrDefault(name) ?? 0;
            if (mem < 20L << 20 && cpu < 0.001 && g < 0.001) continue;
            Exec("""
                INSERT INTO program_hours (hour_ms, name, cpu_sum, cpu_peak, mem_sum, mem_peak, gpu_sum, gpu_peak) VALUES ($h, $n, $c, $c, $m, $m, $g, $g)
                ON CONFLICT (hour_ms, name) DO UPDATE SET cpu_sum = cpu_sum + $c, cpu_peak = MAX(cpu_peak, $c),
                    mem_sum = mem_sum + $m, mem_peak = MAX(mem_peak, $m), gpu_sum = gpu_sum + $g, gpu_peak = MAX(gpu_peak, $g)
                """, ("$h", hour), ("$n", name), ("$c", cpu), ("$m", mem), ("$g", g));
        }
        tx.Commit();
    }

    public void SaveTemps(DateTime now, IEnumerable<(string Kind, string Sensor, double Celsius)> temps)
    {
        using var tx = _db.BeginTransaction();
        foreach (var (kind, sensor, c) in temps)
            Exec("INSERT OR REPLACE INTO temps (t_ms, kind, sensor, c) VALUES ($t, $k, $s, $c)", ("$t", Ms(now)), ("$k", kind), ("$s", sensor), ("$c", c));
        tx.Commit();
    }

    public long TempCount() => Scalar("SELECT COUNT(*) FROM temps");

    public long ProgramSamples() => Scalar("SELECT COALESCE(SUM(n), 0) FROM program_samples");

    public (double Cpu, long Mem, double Gpu) ProgramHour(DateTime hourUtc, string name)
    {
        using var c = Cmd("SELECT cpu_sum, mem_peak, gpu_sum FROM program_hours WHERE hour_ms = $h AND name = $n", [("$h", Ms(hourUtc)), ("$n", name)]);
        using var r = c.ExecuteReader();
        return r.Read() ? (r.GetDouble(0), r.GetInt64(1), r.GetDouble(2)) : (0, 0, 0);
    }

    // shortcut: keeps 90 days of history (~2,900 machine samples and ~2,500 program-hours a day); make it a setting if anyone wants longer.
    // System history (CPU, memory, GPU, per-program use, temperatures) older than `days`; 0 keeps everything.
    public void PruneSystem(DateTime now, int days = 90)
    {
        if (days <= 0) return;
        var t = ("$t", (object)Ms(now.AddDays(-days)));
        Exec("DELETE FROM system WHERE t_ms < $t", t);
        Exec("DELETE FROM program_hours WHERE hour_ms < $t", t);
        Exec("DELETE FROM program_samples WHERE hour_ms < $t", t);
        Exec("DELETE FROM temps WHERE t_ms < $t", t);
        Exec("DELETE FROM battery WHERE t_ms < $t", t);
    }

    public void SaveBattery(DateTime now, Battery.Now b) =>
        Exec("INSERT OR REPLACE INTO battery (t_ms, percent, plugged) VALUES ($t, $p, $a)", ("$t", Ms(now)), ("$p", b.Percent), ("$a", b.Plugged ? 1 : 0));

    public long SystemCount() => Scalar("SELECT COUNT(*) FROM system");

    public long OpenSessionCount() => Scalar("SELECT COUNT(*) FROM open_sessions");
    public long OpenMs() => Scalar("SELECT COALESCE(SUM(end_ms - start_ms), 0) FROM open_sessions");

    public long SessionCount() => Scalar("SELECT COUNT(*) FROM sessions");
    public long SiteSessionCount() => Scalar("SELECT COUNT(*) FROM site_sessions");
    public long AppCount() => Scalar("SELECT COUNT(*) FROM apps");

    // Tracked time since local midnight (sessions that started before midnight are clipped).
    // Screen time between two moments (sessions clipped to them), Sundial's own window left out.
    public TimeSpan TrackedBetween(DateTime fromUtc, DateTime toUtc)
    {
        long ms = Scalar("""
            SELECT COALESCE(SUM(MIN(s.end_ms, $t) - MAX(s.start_ms, $f)), 0) FROM sessions s JOIN apps a ON a.id = s.app_id
            WHERE s.end_ms > $f AND s.start_ms < $t AND a.path NOT LIKE '%\Sundial.exe'
            """, ("$f", Ms(fromUtc)), ("$t", Ms(toUtc)));
        return TimeSpan.FromMilliseconds(ms);
    }

    public void SaveSetting(string key, string value) =>
        Exec("INSERT OR REPLACE INTO settings (key, value) VALUES ($k, $v)", ("$k", key), ("$v", value));

    public TimeSpan TrackedToday()
    {
        long midnight = Ms(DateTime.Today.ToUniversalTime());
        long ms = Scalar("SELECT COALESCE(SUM(end_ms - MAX(start_ms, $m)), 0) FROM sessions WHERE end_ms > $m", ("$m", midnight));
        return TimeSpan.FromMilliseconds(ms);
    }

    // Paths of apps that have a daily limit or blocked hours. Reloaded once a minute, so the per-tick check stays a hash lookup.
    public HashSet<string> LimitedPaths()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var c = Cmd("SELECT path FROM apps WHERE id IN (SELECT app_id FROM limits UNION SELECT app_id FROM block_hours)", []);
        using var r = c.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    // Today's saved time, today's limit and the blocked hours for one app; null if it has neither.
    public (string Name, TimeSpan Used, TimeSpan? Limit, bool Block, DateTime UnblockedUntil, long Id, (int From, int To, int Days)? Hours)? LimitStatus(string path)
    {
        using var c = Cmd($"""
            SELECT a.name, {LimitPlan.Minutes(DateTime.Today)}, COALESCE(l.block, 0), MAX(COALESCE(l.unblock_ms, 0), COALESCE(h.unblock_ms, 0)),
                   COALESCE((SELECT SUM(s.end_ms - MAX(s.start_ms, $m)) FROM sessions s WHERE s.app_id = a.id AND s.end_ms > $m), 0), a.id,
                   h.from_min, h.to_min, h.days
            FROM apps a LEFT JOIN limits l ON l.app_id = a.id LEFT JOIN block_hours h ON h.app_id = a.id
            WHERE a.path = $p AND (l.app_id IS NOT NULL OR h.app_id IS NOT NULL)
            """, [("$m", Ms(DateTime.Today.ToUniversalTime())), ("$p", Key(path))]);
        using var r = c.ExecuteReader();
        if (!r.Read()) return null;
        return (r.GetString(0), TimeSpan.FromMilliseconds(r.GetInt64(4)), r.IsDBNull(1) ? null : TimeSpan.FromMinutes(r.GetInt64(1)), r.GetInt64(2) != 0,
            DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)).UtcDateTime, r.GetInt64(5),
            r.IsDBNull(6) ? null : (r.GetInt32(6), r.GetInt32(7), r.GetInt32(8)));
    }

    // Daily limits per category, set on the Categories page. Reloaded once a minute.
    public Dictionary<string, int> CategoryLimits()
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        using var c = Cmd($"SELECT name, {LimitPlan.Minutes(DateTime.Today)} FROM category_limits l", []);
        using var r = c.ExecuteReader();
        while (r.Read()) d[r.GetString(0)] = r.GetInt32(1);
        return d;
    }

    // Apps and sites the user moved to another category on the Apps page.
    public Dictionary<string, string> CategoryOverrides()
    {
        var overrides = new Dictionary<string, string>();
        using var c = Cmd("SELECT key, category FROM categories", []);
        using var r = c.ExecuteReader();
        while (r.Read()) overrides[r.GetString(0)] = r.GetString(1);
        return overrides;
    }

    // Saved minutes per category today, counted as the dashboard counts them (Sundial itself and hidden sites left out).
    public Dictionary<string, double> TodayByCategory()
    {
        var m = Ms(DateTime.Today.ToUniversalTime());
        var overrides = CategoryOverrides();

        var apps = new List<(string, double, bool)>();
        using (var c = Cmd("""
            SELECT a.path, a.name, SUM(s.end_ms - MAX(s.start_ms, $m)) FROM sessions s JOIN apps a ON a.id = s.app_id
            WHERE s.end_ms > $m AND a.path NOT LIKE '%\Sundial.exe' GROUP BY a.id
            """, [("$m", m)]))
        using (var r = c.ExecuteReader())
            while (r.Read())
                apps.Add((CategoryRules.ForApp(r.GetString(0), r.GetString(1), overrides), r.GetInt64(2) / 60_000.0, Sites.IsBrowser(r.GetString(0))));

        var sites = new List<(string, double)>();
        using (var c = Cmd("""
            SELECT t.name, SUM(s.end_ms - MAX(s.start_ms, $m)) FROM site_sessions s JOIN sites t ON t.id = s.site_id
            WHERE s.end_ms > $m GROUP BY t.id
            """, [("$m", m)]))
        using (var r = c.ExecuteReader())
            while (r.Read())
                if (CategoryRules.ForSite(r.GetString(0), overrides) is var cat && cat != CategoryRules.Hidden) sites.Add((cat, r.GetInt64(1) / 60_000.0));

        return CategoryRules.Split(apps, sites);
    }

    // Average tracked time per day over the 7 days before today (days with no data don't count).
    public TimeSpan? DailyAverage()
    {
        var midnight = DateTime.Today.ToUniversalTime();
        using var c = Cmd("""
            SELECT AVG(t) FROM (
                SELECT SUM(end_ms - start_ms) AS t FROM sessions
                WHERE start_ms >= $from AND start_ms < $to
                GROUP BY date(start_ms / 1000, 'unixepoch', 'localtime'))
            """, [("$from", Ms(midnight.AddDays(-7))), ("$to", Ms(midnight))]);
        var v = c.ExecuteScalar();
        return v is DBNull or null ? null : TimeSpan.FromMilliseconds(Convert.ToDouble(v));
    }

    // Focus sessions, started on the Focus page (end_ms is null while one runs; apps are app ids, comma-separated).
    // The running one: when it's planned to end, how often it blocked, and the name of `path` if it's one of its apps.
    public (long Id, DateTime Start, DateTime PlanEnd, int Blocked, string? BlocksName)? ActiveFocus(string? path)
    {
        using var c = Cmd("""
            SELECT f.id, f.start_ms, f.start_ms + f.plan_ms, f.blocked,
                   (SELECT a.name FROM apps a WHERE a.path = $p AND instr(',' || f.apps || ',', ',' || a.id || ',') > 0)
            FROM focus_sessions f WHERE f.end_ms IS NULL ORDER BY f.id DESC LIMIT 1
            """, [("$p", path == null ? "" : Key(path))]);
        using var r = c.ExecuteReader();
        if (!r.Read()) return null;
        static DateTime Utc(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        return (r.GetInt64(0), Utc(r.GetInt64(1)), Utc(r.GetInt64(2)), r.GetInt32(3), r.IsDBNull(4) ? null : r.GetString(4));
    }

    public long StartFocus(DateTime startUtc, TimeSpan plan, IEnumerable<long> appIds) =>
        Scalar("INSERT INTO focus_sessions (start_ms, plan_ms, apps) VALUES ($s, $p, $a) RETURNING id",
            ("$s", Ms(startUtc)), ("$p", (long)plan.TotalMilliseconds), ("$a", string.Join(',', appIds)));

    // Daily goals, set on the Goals page. Reloaded once a minute.
    public List<(long Id, string Kind, string Target, int Minutes)> Goals()
    {
        var list = new List<(long, string, string, int)>();
        using var c = Cmd("SELECT id, kind, target, minutes FROM goals", []);
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3)));
        return list;
    }

    // Projects and their keywords, set on the Projects page. Reloaded once a minute.
    public List<(long Id, string[] Keywords)> Projects()
    {
        var list = new List<(long, string[])>();
        using var c = Cmd("SELECT id, keywords FROM projects ORDER BY id", []);
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add((r.GetInt64(0), ProjectRule.Keywords(r.GetString(1))));
        return list;
    }

    public long ProjectSessionCount() => Scalar("SELECT COUNT(*) FROM project_sessions");

    // Minutes in focus sessions started today, as far as each has run (not past its planned end).
    public double FocusMinutesToday()
    {
        long now = Ms(DateTime.UtcNow);
        return Scalar("""
            SELECT COALESCE(SUM(MIN(COALESCE(end_ms, $now), start_ms + plan_ms, $now) - start_ms), 0)
            FROM focus_sessions WHERE start_ms >= $m
            """, ("$now", now), ("$m", Ms(DateTime.Today.ToUniversalTime()))) / 60_000.0;
    }

    public void FocusBlocked(long id) => Exec("UPDATE focus_sessions SET blocked = blocked + 1 WHERE id = $id", ("$id", id));
    public void EndFocus(long id, DateTime endUtc) => Exec("UPDATE focus_sessions SET end_ms = $e WHERE id = $id", ("$e", Ms(endUtc)), ("$id", id));

    public void AddAlert(string kind, string title, string detail) =>
        Exec("INSERT INTO alerts (time_ms, kind, title, detail) VALUES ($t, $k, $ti, $d)",
            ("$t", Ms(DateTime.UtcNow)), ("$k", kind), ("$ti", title), ("$d", detail));

    // Alerts sent since then, oldest first: the repeat limits pick up where they were after a restart.
    public List<(string Kind, string Title, DateTime Utc)> AlertsSince(DateTime utc)
    {
        var list = new List<(string, string, DateTime)>();
        using var c = Cmd("SELECT kind, title, time_ms FROM alerts WHERE time_ms >= $t ORDER BY time_ms", [("$t", Ms(utc))]);
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add((r.GetString(0), r.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)).UtcDateTime));
        return list;
    }

    // Custom alerts from the Limits page; read once a minute.
    public List<Rule> LoadRules()
    {
        var list = new List<Rule>();
        using var c = Cmd("SELECT id, kind, value FROM rules WHERE enabled = 1", []);
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add(new Rule(r.GetInt64(0), r.GetString(1), r.GetInt32(2)));
        return list;
    }

    // Written by the Settings page; read once a minute.
    public Dictionary<string, string> LoadSettings()
    {
        var d = new Dictionary<string, string>();
        using var c = Cmd("SELECT key, value FROM settings", []);
        using var r = c.ExecuteReader();
        while (r.Read()) d[r.GetString(0)] = r.GetString(1);
        return d;
    }

    public Dictionary<string, Baseline> LoadBaselines()
    {
        var d = new Dictionary<string, Baseline>(StringComparer.OrdinalIgnoreCase);
        using var c = Cmd("SELECT name, mem, samples FROM baselines", []);
        using var r = c.ExecuteReader();
        while (r.Read()) d[r.GetString(0)] = new Baseline(r.GetDouble(1), r.GetInt64(2));
        return d;
    }

    public void SaveBaselines(IReadOnlyDictionary<string, Baseline> all)
    {
        using var tx = _db.BeginTransaction();
        foreach (var (name, b) in all)
            Exec("INSERT INTO baselines (name, mem, samples) VALUES ($n, $m, $s) ON CONFLICT(name) DO UPDATE SET mem = $m, samples = $s",
                ("$n", name), ("$m", b.Mem), ("$s", b.Samples));
        tx.Commit();
    }

    long AppId(string path)
    {
        var key = Key(path);
        if (_appIds.TryGetValue(key, out var id)) return id;
        var found = Scalar("SELECT COALESCE((SELECT id FROM apps WHERE path = $p), -1)", ("$p", key));
        // Saved without an icon, or a Store app (named from its manifest since): describe it again, once per run.
        if (found >= 0 && Scalar("SELECT icon IS NULL OR path LIKE '%\\WindowsApps\\%' FROM apps WHERE id = $id", ("$id", found)) == 1)
        {
            var (name, icon) = _describe(path);
            if (icon != null) Exec("UPDATE apps SET name = $n, icon = $i WHERE id = $id", ("$n", name), ("$i", icon), ("$id", found));
        }
        if (found < 0)
        {
            var (name, icon) = _describe(path); // the real path: name and icon come from the exe itself
            found = Scalar("INSERT INTO apps (path, name, icon) VALUES ($p, $n, $i) RETURNING id",
                ("$p", key), ("$n", name), ("$i", (object?)icon ?? DBNull.Value));
        }
        return _appIds[key] = found;
    }

    static long Ms(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    void Exec(string sql, params (string, object)[] args) { using var c = Cmd(sql, args); c.ExecuteNonQuery(); }
    long Scalar(string sql, params (string, object)[] args) { using var c = Cmd(sql, args); return Convert.ToInt64(c.ExecuteScalar()); }

    SqliteCommand Cmd(string sql, (string, object)[] args)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        foreach (var (k, v) in args) c.Parameters.AddWithValue(k, v);
        return c;
    }

    public void Dispose() => _db.Dispose();
}
