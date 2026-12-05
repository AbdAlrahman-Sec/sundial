using Microsoft.Data.Sqlite;

namespace Sundial.App;

public sealed record AppUsage(string Name, string? IconFile, TimeSpan Time);
public sealed record DayData(TimeSpan Total, double[] HourMinutes, List<AppUsage> Apps, TimeSpan? Average);

// Reads what the agent wrote. Read-only: the agent is the only writer.
public static class Data
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sundial");
    public static string IconDir => Path.Combine(Dir, "icons");

    public static DayData Load(DateTime day)
    {
        var dayStart = day.Date;
        var hours = new double[24];
        var perApp = new Dictionary<long, (string Name, string? Icon, double Ms)>();
        var perDay = new Dictionary<DateTime, double>(); // the 7 days before, for the average
        var dbPath = Path.Combine(Dir, "sundial.db");
        if (!File.Exists(dbPath)) return new DayData(TimeSpan.Zero, hours, [], null);

        using var db = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT s.start_ms, s.end_ms, a.id, a.name, a.icon
            FROM sessions s JOIN apps a ON a.id = s.app_id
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
                var id = r.GetInt64(2);
                var prev = perApp.GetValueOrDefault(id, (r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), 0));
                perApp[id] = (prev.Name, prev.Icon, prev.Ms + inDay * 60_000);
            }
            // Sessions before the chosen day feed the average (split at midnight only roughly: by start date).
            if (start < dayStart)
                perDay[start.Date] = perDay.GetValueOrDefault(start.Date) + (Min(end, dayStart) - start).TotalMilliseconds;
        }

        var apps = perApp.Values
            .Select(a => new AppUsage(a.Name, a.Icon, TimeSpan.FromMilliseconds(a.Ms)))
            .Where(a => a.Time >= TimeSpan.FromMinutes(1))
            .OrderByDescending(a => a.Time)
            .ToList();
        var total = TimeSpan.FromMinutes(hours.Sum());
        TimeSpan? avg = perDay.Count > 0 ? TimeSpan.FromMilliseconds(perDay.Values.Average()) : null;
        return new DayData(total, hours, apps, avg);
    }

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
    static long Ms(DateTime local) => new DateTimeOffset(local).ToUnixTimeMilliseconds();
    static DateTime Local(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
}
