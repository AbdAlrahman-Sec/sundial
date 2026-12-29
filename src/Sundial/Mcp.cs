using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sundial.App;

// `Sundial.exe --mcp`: a Model Context Protocol server on stdin and stdout, for an AI app the user connects themselves.
// Read-only unless started with --allow-changes too, which adds the tools that set limits and goals and start a focus session.
// It never opens a connection of its own.
// One JSON-RPC message per line, as MCP's stdio transport sends them. No window is made.
internal static class Mcp
{
    static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"]; // newest first

    const string DayArgs = """
        {"type":"object","properties":{
        "from":{"type":"string","description":"First day, as YYYY-MM-DD in the PC's local time. Default: today."},
        "days":{"type":"integer","minimum":1,"maximum":92,"description":"How many days, counting from that day. Default: 1."}}}
        """;

    const string Minutes = """ "minutes_a_day":{"type":"integer","minimum":0,"maximum":1440,"description":"Minutes a day. 0 removes it."} """;

    // Changes: offered only with --allow-changes. Each is something the dashboard's own pages do, and can be undone the same way.
    static readonly (string Name, string About, string Args, Func<JsonObject?, JsonNode> Run, bool Changes)[] Tools =
    [
        ("screen_time", "Time the user spent on this PC: minutes per day, per app, per website and per category. It counts the app in front while the user is active, not apps that are merely open.", DayArgs, ScreenTime, false),
        ("pc_health", "How the PC ran: processor, memory and graphics card load (average and peak), temperatures, and the programs that used the most.", DayArgs, PcHealth, false),
        ("alerts", "The alerts Sundial showed the user, newest first: time limits reached, goals, focus sessions, a hot or busy PC, low disk space and the like. With no from, it gives the days up to today: 7, unless days says otherwise.", DayArgs, Alerts, false),
        ("what_changed", "Why the PC may be running differently: the days its usual memory use, processor load, temperature or number of crashes moved to a new level, what may be behind each, and what changed on it, newest first (installs, updates, removals, Windows updates, drivers, new startup programs, crashes, and stop: it went off without shutting down). Being close in time is not proof. A suspect marked likely was measured to grow by a good part of the move; any other only happened around the same day, so say it may be the reason, never that it is. Windows keeps these records for about two months and does not note every removal.",
            """{"type":"object","properties":{"days":{"type":"integer","minimum":1,"maximum":60,"description":"How many days back the list of changes goes. Default: 60. The levels are always judged over 60 days."}}}""", WhatChanged, false),
        ("habits", "The user's daily time limits, goals with the last 7 days of progress, and recent focus sessions.", """{"type":"object","properties":{}}""", Habits, false),
        ("set_limit", "Set, change or remove the daily time limit of one app or one category, the same every day: it replaces a limit that differs by day. Sundial warns the user when the time is nearly up and when it is reached.",
            """{"type":"object","required":["minutes_a_day"],"properties":{"app":{"type":"string","description":"The app's name, as screen_time gives it. Give app or category, not both."},"category":{"type":"string","description":"The category's name."},""" + Minutes
            + ""","block":{"type":"boolean","description":"Apps only: once the time is up, keep the app minimized for the rest of the day. Default: false."}}}""", SetLimit, true),
        ("set_goal", "Set, change or remove a daily goal: at least so many minutes in a category, or in focus sessions.",
            """{"type":"object","required":["goal","minutes_a_day"],"properties":{"goal":{"type":"string","description":"A category's name, or focus for focus sessions."},""" + Minutes + "}}", SetGoal, true),
        ("focus_session", "Start a focus session now, or end the one that is running. While it runs, Sundial minimizes the apps named whenever they are opened.",
            """{"type":"object","required":["minutes"],"properties":{"minutes":{"type":"integer","minimum":0,"maximum":240,"description":"How long, from now. 0 ends the running session."},"block_apps":{"type":"array","items":{"type":"string"},"description":"Names of the apps to keep away, as screen_time gives them."}}}""", Focus, true),
    ];

    public static int Run(bool changes)
    {
        var utf8 = new UTF8Encoding(false);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
        while (input.ReadLine() is { } line)
            if (line.Length > 0 && Answer(line, changes, ask: true) is { } reply) output.WriteLine(reply);
        return 0; // the client closed its end
    }

    // The reply to one message, or null when it needs none (a notification).
    // ask: only while the user lets AI apps use Sundial, looked up for every call, so turning it off in Settings holds at once.
    public static string? Answer(string line, bool changes = false, bool ask = false)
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
                    ["instructions"] = "Sundial records how this Windows PC is used and how it runs. Everything comes from the PC itself: its local database and, for what_changed, the records Windows keeps. Times are minutes; dates and times are the PC's local time."
                        + (changes ? " The user has allowed changes: limits, goals and focus sessions. Make one only when the user asks for it." : " Everything here is read-only."),
                },
                "ping" => new JsonObject(),
                "tools/list" => new JsonObject
                {
                    ["tools"] = new JsonArray(Tools.Where(t => changes || !t.Changes).Select(t => (JsonNode)new JsonObject
                    {
                        ["name"] = t.Name, ["description"] = t.About, ["inputSchema"] = JsonNode.Parse(t.Args),
                        ["annotations"] = new JsonObject { ["readOnlyHint"] = !t.Changes, ["destructiveHint"] = false },
                    }).ToArray()),
                },
                "tools/call" => Call(args, changes, ask),
                _ => null,
            };
            return result == null ? Error(id, -32601, "Method not found: " + method)
                : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { return Error(id, -32700, "Not a JSON object"); } // ArgumentException: the same name twice in one object
    }

    static string Error(JsonNode? id, int code, string message) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString();

    // A tool's answer goes back as text holding JSON; what went wrong goes back as text too, for the model to read.
    static JsonNode Call(JsonObject? p, bool changes, bool ask)
    {
        string text;
        bool failed = false;
        try
        {
            var name = p?["name"] is JsonValue n && n.TryGetValue(out string? s) ? s : null;
            var tool = Tools.FirstOrDefault(t => t.Name == name && (changes || !t.Changes)); // a change tool that wasn't offered doesn't exist
            if (tool.Run == null) throw new ArgumentException($"There is no tool named {name}.");
            if (ask && !Package.Allows(Data.Settings(), "ai")) throw new InvalidOperationException("The user has not let AI apps use Sundial. They can turn it on in Sundial, under Settings, AI apps.");
            text = tool.Run(p?["arguments"] as JsonObject).ToJsonString();
        }
        catch (Exception e) // reading Windows' records can fail in many ways, and none of them may end the connection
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

    // The one name the model means: an exact match, else the only one that contains it. Otherwise it is told what there is.
    public static string Pick(IReadOnlyList<string> names, string wanted, string kind)
    {
        var hit = names.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (hit != null) return hit;
        var near = names.Where(n => n.Contains(wanted, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (near.Count == 1) return near[0];
        throw new ArgumentException(near.Count > 1 ? $"Several {kind} names contain \"{wanted}\": {string.Join(", ", near.Take(10))}. Use one of them in full."
            : $"There is no {kind} named \"{wanted}\". Some that exist: {string.Join(", ", names.Take(15))}.");
    }

    static string? Text(JsonObject? a, string key) => a?[key] is JsonValue v && v.TryGetValue(out string? s) && s.Trim().Length > 0 ? s.Trim() : null;

    static int Whole(JsonObject? a, string key, int max) => a?[key] is JsonValue v && v.TryGetValue(out int n) && n >= 0 && n <= max ? n
        : throw new ArgumentException($"{key} must be a whole number from 0 to {max}.");

    // Most used first, so of two apps with one name the one the user means comes first. Reading them also loads the user's own categories.
    static List<AppTotal> Apps() => Data.AllApps().OrderByDescending(x => x.All).ToList();
    static AppTotal App(List<AppTotal> apps, string wanted) { var name = Pick(apps.Select(x => x.Name).ToList(), wanted, "app"); return apps.First(x => x.Name == name); }
    static string Category(string wanted) => Pick(Categories.All.Select(c => c.Name).ToList(), wanted, "category");
    static JsonNode Done(string what) => new JsonObject { ["done"] = what };

    static JsonNode SetLimit(JsonObject? a)
    {
        int minutes = Whole(a, "minutes_a_day", 1440);
        string? app = Text(a, "app"), category = Text(a, "category");
        if ((app == null) == (category == null)) throw new ArgumentException("Name one app or one category, not both.");
        bool block = minutes > 0 && app != null && a?["block"] is JsonValue b && b.TryGetValue(out bool on) && on;
        var apps = Apps();
        string name;
        if (app != null) { var found = App(apps, app); name = found.Name; Data.SetLimit(found.Id, minutes == 0 ? null : minutes, block); }
        else { name = Category(category!); Data.SetCategoryLimit(name, minutes == 0 ? null : minutes); }
        return Done(minutes == 0 ? $"{name} has no daily limit now." : $"{name} is limited to {minutes} minutes a day{(block ? " and is blocked once that is used up" : "")}. It applies within a minute.");
    }

    static JsonNode SetGoal(JsonObject? a)
    {
        int minutes = Whole(a, "minutes_a_day", 1440);
        var goal = Text(a, "goal") ?? throw new ArgumentException("goal must be a category's name, or focus.");
        bool focus = goal.StartsWith("focus", StringComparison.OrdinalIgnoreCase);
        Apps();
        var target = focus ? "" : Category(goal);
        var old = Data.Goals().FirstOrDefault(g => focus ? g.Kind == "focus" : g.Kind == "category" && g.Target.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (minutes == 0) { if (old != null) Data.DeleteGoal(old.Id); }
        else if (old != null) Data.SetGoal(old.Id, minutes);
        else Data.AddGoal(focus ? "focus" : "category", target, minutes);
        var what = focus ? "focus sessions" : target;
        return Done(minutes == 0 ? $"There is no daily goal for {what} now." : $"The daily goal for {what} is {minutes} minutes.");
    }

    static JsonNode Focus(JsonObject? a)
    {
        int minutes = Whole(a, "minutes", 240);
        if (minutes == 0)
        {
            var running = Data.FocusHistory(1).FirstOrDefault(s => s.Running); // read first, so the reply can say what was ended
            Data.EndFocus();
            return Done(running == null ? "No focus session was running, so nothing changed."
                : $"Ended the focus session that started at {running.Start:HH:mm}. It ran {Math.Round(running.Length.TotalMinutes)} of its {running.Planned.TotalMinutes:0} minutes.");
        }
        var apps = Apps();
        var block = (a?["block_apps"] as JsonArray ?? []).Select(n => n is JsonValue v && v.TryGetValue(out string? s) ? App(apps, s) : throw new ArgumentException("block_apps must be app names.")).ToList();
        Data.StartFocus(minutes, block.Select(x => x.Id).Distinct());
        return Done($"A {minutes}-minute focus session started at {DateTime.Now:HH:mm}" + (block.Count > 0 ? $", keeping away {string.Join(", ", block.Select(x => x.Name).Distinct())}." : "."));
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
            .Select(x => new JsonObject { ["time"] = Time(x.Time), ["kind"] = x.Kind, ["title"] = x.Title, ["detail"] = x.Kind == "startup" ? x.Detail[(x.Detail.LastIndexOf('\\') + 1)..] : x.Detail }));
    }

    static JsonNode WhatChanged(JsonObject? a)
    {
        int days = Shifts.History;
        if (a?["days"] is JsonValue d && (!d.TryGetValue(out days) || days is < 1 or > Shifts.History))
            throw new ArgumentException($"days must be a whole number from 1 to {Shifts.History}.");
        try { return ChangesOf(Shifts.Report(DateTime.Today), DateTime.Today.AddDays(1 - days)); }
        finally { GC.Collect(2, GCCollectionMode.Aggressive); } // about 10 MB, in a process that stays for as long as the AI app is open
    }

    // Never where a program lives: only its name.
    public static JsonObject ChangesOf(ChangeReport r, DateTime from, int most = 150)
    {
        var (title, note) = Shifts.Verdict(r);
        var changes = Changes.Fold(r.Timeline.Where(c => c.At >= from).ToList());
        var o = new JsonObject
        {
            ["verdict"] = title, ["note"] = note, ["days_recorded"] = r.Days.Count,
            ["moved"] = Arr(r.Shifts.Select(s => new JsonObject
            {
                ["what"] = s.Metric, ["title"] = s.Title, ["day"] = Day(s.Day), ["usual_before"] = R(s.Before), ["usual_since"] = R(s.After),
                ["unit"] = s.Unit == "count" ? "count a day" : s.Unit, ["worse"] = s.Worse,
                ["suspects"] = Arr(s.Suspects.Select(x => new JsonObject { ["name"] = x.Name, ["likely"] = x.Likely, ["why"] = x.Why })),
            })),
            ["changes"] = Arr(changes.Take(most).Select(c => new JsonObject
                { ["time"] = c.DayOnly ? Day(c.At) : Time(c.At), ["kind"] = c.Kind, ["name"] = c.Name, ["detail"] = c.Detail, ["count"] = c.Count })),
        };
        if (changes.Count > most) o["older_changes_left_out"] = changes.Count - most;
        return o;
    }

    static JsonNode Habits(JsonObject? a)
    {
        var goals = Data.Goals();
        var week = Data.GoalHistory(goals, DateTime.Today.AddDays(-6), 7);
        return new JsonObject
        {
            ["app_limits"] = Arr(Data.AllApps().Where(x => x.LimitMinutes != null).Select(x => new JsonObject
                { ["app"] = x.Name, [x.LimitVaries ? "limit_minutes_today_other_days_differ" : "limit_minutes_a_day"] = x.LimitMinutes, ["minutes_today"] = R(x.Today.TotalMinutes) })),
            ["category_limits"] = Arr(Data.CategoryLimits().Select(kv => new JsonObject { ["category"] = kv.Key, [kv.Value.Varies ? "limit_minutes_today_other_days_differ" : "limit_minutes_a_day"] = kv.Value.Minutes })),
            ["blocked_hours"] = Arr(Data.BlockHours().Join(Data.AllApps(), h => h.Key, x => x.Id, (h, x) => new JsonObject
                { ["app"] = x.Name, ["from"] = LimitPlan.Clock(h.Value.From), ["to"] = LimitPlan.Clock(h.Value.To), ["days"] = Ui.Days(h.Value.Days) })),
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
