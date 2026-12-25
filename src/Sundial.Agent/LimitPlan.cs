namespace Sundial;

// Limits that differ by day, and hours when an app is blocked. Shared by the agent and the dashboard (linked into both projects).
// Days are a bit per weekday, Sunday = 1 (DayOfWeek's own order).
public static class LimitPlan
{
    public const int EveryDay = 127;

    // Added to databases from before this existed. Each fails harmlessly when it is already there.
    public static readonly string[] Upgrades =
    [
        "CREATE TABLE IF NOT EXISTS block_hours (app_id INTEGER PRIMARY KEY, from_min INTEGER NOT NULL, to_min INTEGER NOT NULL, days INTEGER NOT NULL, unblock_ms INTEGER NOT NULL DEFAULT 0)",
        "CREATE TABLE IF NOT EXISTS battery (t_ms INTEGER PRIMARY KEY, percent INTEGER NOT NULL, plugged INTEGER NOT NULL)",
        "ALTER TABLE limits ADD COLUMN alt_minutes INTEGER NOT NULL DEFAULT 0", // the time on alt_days; minutes is every other day's
        "ALTER TABLE limits ADD COLUMN alt_days INTEGER NOT NULL DEFAULT 0",
        "ALTER TABLE category_limits ADD COLUMN alt_minutes INTEGER NOT NULL DEFAULT 0",
        "ALTER TABLE category_limits ADD COLUMN alt_days INTEGER NOT NULL DEFAULT 0",
    ];

    // SQL for the minutes a limit allows on that day; l is the limits (or category_limits) row.
    public static string Minutes(DateTime day) => $"CASE WHEN (l.alt_days >> {(int)day.DayOfWeek}) & 1 THEN l.alt_minutes ELSE l.minutes END";

    public static bool Has(int days, DayOfWeek day) => (days >> (int)day & 1) != 0;

    // When the block running now ends; null when none is. Hours past midnight belong to the day they started on.
    public static DateTime? BlockedUntil(DateTime now, int from, int to, int days)
    {
        foreach (var day in new[] { now.Date, now.Date.AddDays(-1) })
        {
            DateTime start = day.AddMinutes(from), end = day.AddMinutes(to > from ? to : to + 1440);
            if (Has(days, day.DayOfWeek) && now >= start && now < end) return end;
        }
        return null;
    }

    public static string Clock(int minutes) => $"{minutes / 60 % 24:00}:{minutes % 60:00}";
}
