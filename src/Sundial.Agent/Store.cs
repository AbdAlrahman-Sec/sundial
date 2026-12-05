using Microsoft.Data.Sqlite;

namespace Sundial.Agent;

// Local SQLite file. Times are stored as UTC unix milliseconds.
public sealed class Store : IDisposable
{
    readonly SqliteConnection _db;
    readonly Func<string, (string Name, string? Icon)> _describe;
    readonly Dictionary<string, long> _appIds = new(StringComparer.OrdinalIgnoreCase);
    // Last written row, so a session that continues across flushes extends that row instead of adding one.
    long _lastRow = -1, _lastApp = -1, _lastEnd = -1;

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
            """);
    }

    public void Save(IReadOnlyList<Session> sessions)
    {
        if (sessions.Count == 0) return;
        using var tx = _db.BeginTransaction();
        try
        {
            foreach (var s in sessions)
            {
                long app = AppId(s.App), start = Ms(s.Start), end = Ms(s.End);
                if (app == _lastApp && start == _lastEnd)
                {
                    Exec("UPDATE sessions SET end_ms = $e WHERE id = $id", ("$e", end), ("$id", _lastRow));
                }
                else
                {
                    _lastRow = Scalar("INSERT INTO sessions (app_id, start_ms, end_ms) VALUES ($a, $s, $e) RETURNING id",
                        ("$a", app), ("$s", start), ("$e", end));
                    _lastApp = app;
                }
                _lastEnd = end;
            }
            tx.Commit();
        }
        catch
        {
            // The transaction rolls back, so forget ids that may no longer exist.
            _appIds.Clear();
            _lastRow = _lastApp = _lastEnd = -1;
            throw;
        }
    }

    public long SessionCount() => Scalar("SELECT COUNT(*) FROM sessions");

    // Tracked time since local midnight (sessions that started before midnight are clipped).
    public TimeSpan TrackedToday()
    {
        long midnight = Ms(DateTime.Today.ToUniversalTime());
        long ms = Scalar("SELECT COALESCE(SUM(end_ms - MAX(start_ms, $m)), 0) FROM sessions WHERE end_ms > $m", ("$m", midnight));
        return TimeSpan.FromMilliseconds(ms);
    }

    long AppId(string path)
    {
        if (_appIds.TryGetValue(path, out var id)) return id;
        var found = Scalar("SELECT COALESCE((SELECT id FROM apps WHERE path = $p), -1)", ("$p", path));
        if (found < 0)
        {
            var (name, icon) = _describe(path);
            found = Scalar("INSERT INTO apps (path, name, icon) VALUES ($p, $n, $i) RETURNING id",
                ("$p", path), ("$n", name), ("$i", (object?)icon ?? DBNull.Value));
        }
        return _appIds[path] = found;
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
