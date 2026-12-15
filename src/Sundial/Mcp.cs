using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Sundial.App;

// `Sundial.exe --mcp`: a Model Context Protocol server on stdin and stdout, for an AI app the user connects themselves.
// Read-only: it answers from the database, never writes to it, and opens no connection of its own.
// One JSON-RPC message per line, as MCP's stdio transport sends them. No window is made.
internal static class Mcp
{
    static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"]; // newest first

    const string DayArgs = """
        {"type":"object","properties":{
        "from":{"type":"string","description":"First day, as YYYY-MM-DD in the PC's local time. Default: today."},
        "days":{"type":"integer","minimum":1,"maximum":92,"description":"How many days, counting from that day. Default: 1."}}}
        """;

    static readonly (string Name, string About, string Args, Func<JsonObject?, JsonNode> Run)[] Tools =
    [
        ("screen_time", "Time the user spent on this PC: minutes per day, per app, per website and per category. It counts the app in front while the user is active, not apps that are merely open.", DayArgs, ScreenTime),
        ("pc_health", "How the PC ran: processor, memory and graphics card load (average and peak), temperatures, and the programs that used the most.", DayArgs, PcHealth),
        ("alerts", "The alerts Sundial showed the user, newest first: time limits reached, goals, focus sessions, a hot or busy PC, low disk space and the like. With no from, it gives the days up to today: 7, unless days says otherwise.", DayArgs, Alerts),
        ("habits", "The user's daily time limits, goals with the last 7 days of progress, and recent focus sessions.", """{"type":"object","properties":{}}""", Habits),
    ];

    public static int Run()
    {
        var utf8 = new UTF8Encoding(false);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
        while (input.ReadLine() is { } line)
            if (line.Length > 0 && Answer(line) is { } reply) output.WriteLine(reply);
        return 0; // the client closed its end
    }

    // The reply to one message, or null when it needs none (a notification).
    public static string? Answer(string line)
    {
        JsonNode? id = null;
        try
        {
            var msg = JsonNode.Parse(line) as JsonObject ?? throw new JsonException();
            id = msg["id"]?.DeepClone();
            if (id == null || msg["method"] is not JsonValue m || !m.TryGetValue(out string? method)) return null;
            var args = msg["params"] as JsonObject;
            JsonNode? result = method switch
            {
                "initialize" => new JsonObject
                {
                    ["protocolVersion"] = args?["protocolVersion"] is JsonValue v && v.TryGetValue(out string? asked) && Versions.Contains(asked) ? asked : Versions[0],
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "sundial", ["version"] = typeof(Mcp).Assembly.GetName().Version!.ToString(3) },
                    ["instructions"] = "Sundial records how this Windows PC is used and how it runs. Everything here is read-only and comes from the PC's local database. Times are minutes; dates and times are the PC's local time.",
                },
                "ping" => new JsonObject(),
                "tools/list" => new JsonObject
                {
                    ["tools"] = new JsonArray(Tools.Select(t => (JsonNode)new JsonObject
                    {
                        ["name"] = t.Name, ["description"] = t.About, ["inputSchema"] = JsonNode.Parse(t.Args),
                        ["annotations"] = new JsonObject { ["readOnlyHint"] = true },
                    }).ToArray()),
                },
                "tools/call" => Call(args),
                _ => null,
            };
            return result == null ? Error(id, -32601, "Method not found: " + method)
                : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();
        }
        catch (JsonException) { return Error(id, -32700, "Not a JSON object"); }
    }

    static string Error(JsonNode? id, int code, string message) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString();

    // A tool's answer goes back as text holding JSON; what went wrong goes back as text too, for the model to read.
    static JsonNode Call(JsonObject? p)
    {
        string text;
        bool failed = false;
        try
        {
            var name = p?["name"] is JsonValue n && n.TryGetValue(out string? s) ? s : null;
            var tool = Tools.FirstOrDefault(t => t.Name == name);
            if (tool.Run == null) throw new ArgumentException($"There is no tool named {name}.");
            text = tool.Run(p?["arguments"] as JsonObject).ToJsonString();
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException or SqliteException or IOException)
        {
            (text, failed) = (e.Message, true);
        }
        return new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = failed };
    }

    // "from" and "days", checked: a model sends what it likes.
    public static (DateTime From, int Days) Range(JsonObject? a, DateTime today)
    {
        var from = today;
        if (a?["from"] is JsonValue f && (!f.TryGetValue(out string? s) || !DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out from)))
            throw new ArgumentException("from must be a day written as YYYY-MM-DD.");
        int days = 1;
        if (a?["days"] is JsonValue d && (!d.TryGetValue(out days) || days is < 1 or > 92))
            throw new ArgumentException("days must be a whole number from 1 to 92.");
        return (from, days);
    }

    static JsonArray Arr(IEnumerable<JsonNode> items) => new(items.ToArray());
    static double R(double x) => Math.Round(x, 1);
    static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    static string Time(DateTime d) => d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    static JsonNode ScreenTime(JsonObject? a)
    {
        var (from, days) = Range(a, DateTime.Today);
        var r = Data.LoadRange(from, days);
        var o = new JsonObject
        {
            ["days"] = Arr(r.DayMinutes.Select((m, i) => new JsonObject { ["date"] = Day(from.AddDays(i)), ["minutes"] = R(m) })),
            ["apps"] = Arr(r.Apps.Take(40).Select(x => new JsonObject { ["name"] = x.Name, ["category"] = x.Category, ["minutes"] = R(x.Time.TotalMinutes) })),
            ["websites"] = Arr(r.Sites.OrderByDescending(x => x.Time).Take(40).Select(x => new JsonObject { ["name"] = x.Name, ["category"] = x.Category, ["minutes"] = R(x.Time.TotalMinutes) })),
            ["categories"] = Arr(Categories.Split(r.Apps, r.Sites).Select(c => new JsonObject { ["name"] = c.Name, ["minutes"] = R(c.Time.TotalMinutes) })),
        };
        if (days == 1) o["minutes_in_each_hour_from_midnight"] = Arr(Data.Load(from).HourMinutes.Select(m => (JsonNode)R(m)));
        return o;
    }

    static JsonNode PcHealth(JsonObject? a)
    {
        var (from, days) = Range(a, DateTime.Today);
        var to = from.AddDays(days);
        var sys = Data.System(from, to);
        JsonNode? Load(SysSummary? s) => s == null ? null
            : new JsonObject { ["average_percent"] = R(s.Average * 100), ["peak_percent"] = R(s.Peak * 100), ["peak_at"] = Time(s.PeakAt) };
        var (programs, _) = Data.Programs(from, to);
        return new JsonObject
        {
            ["processor"] = Load(sys.Cpu), ["memory"] = Load(sys.Mem), ["graphics_card"] = Load(sys.Gpu),
            ["temperatures"] = Arr(Data.Temps(from, to).Select(t => new JsonObject
            {
                ["sensor"] = t.Name, ["kind"] = t.Kind, ["average_celsius"] = R(t.Summary.Average), ["peak_celsius"] = R(t.Summary.Peak), ["peak_at"] = Time(t.Summary.PeakAt),
            })),
            ["programs_by_memory"] = Arr(programs.OrderByDescending(p => p.MemAvg).Take(15).Select(p => new JsonObject
            {
                ["name"] = p.Name, ["file"] = p.Exe, ["processor_average_percent"] = R(p.CpuAvg * 100), ["processor_peak_percent"] = R(p.CpuPeak * 100),
                ["memory_average_mb"] = R(p.MemAvg / (1 << 20)), ["memory_peak_mb"] = R(p.MemPeak / (double)(1 << 20)), ["graphics_average_percent"] = R(p.GpuAvg * 100),
            })),
        };
    }

    static JsonNode Alerts(JsonObject? a)
    {
        var (from, days) = Range(a, DateTime.Today);
        if (a?.ContainsKey("from") != true) // no day named: the days up to today, a week unless told
        {
            if (a?.ContainsKey("days") != true) days = 7;
            from = DateTime.Today.AddDays(1 - days);
        }
        return Arr(Data.AlertHistory(null, 2000).Where(x => x.Time >= from && x.Time < from.AddDays(days))
            .Select(x => new JsonObject { ["time"] = Time(x.Time), ["kind"] = x.Kind, ["title"] = x.Title, ["detail"] = x.Detail }));
    }

    static JsonNode Habits(JsonObject? a)
    {
        var goals = Data.Goals();
        var week = Data.GoalHistory(goals, DateTime.Today.AddDays(-6), 7);
        return new JsonObject
        {
            ["app_limits"] = Arr(Data.AllApps().Where(x => x.LimitMinutes != null).Select(x => new JsonObject
                { ["app"] = x.Name, ["limit_minutes_a_day"] = x.LimitMinutes, ["minutes_today"] = R(x.Today.TotalMinutes) })),
            ["category_limits"] = Arr(Data.CategoryLimits().Select(kv => new JsonObject { ["category"] = kv.Key, ["limit_minutes_a_day"] = kv.Value })),
            ["goals"] = Arr(goals.Select(g => new JsonObject
            {
                ["goal"] = g.Kind == "focus" ? "focus sessions" : g.Target, ["at_least_minutes_a_day"] = g.Minutes,
                ["minutes_on_each_of_the_last_7_days_oldest_first"] = Arr(week[g.Id].Select(m => (JsonNode)R(m))),
            })),
            ["focus_sessions"] = Arr(Data.FocusHistory(30).Select(f => new JsonObject
                { ["start"] = Time(f.Start), ["planned_minutes"] = R(f.Planned.TotalMinutes), ["minutes"] = R(f.Length.TotalMinutes), ["distractions_blocked"] = f.Blocked })),
        };
    }
}
