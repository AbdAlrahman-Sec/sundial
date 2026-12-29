using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Sundial.App;

internal static partial class Program
{
    public static bool StartWithPopup, StartWithWarn;
    static EventWaitHandle _popup = null!, _dashboard = null!, _warn = null!;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();
        if (args.Contains("--mcp")) return Mcp.Run(args.Contains("--allow-changes")); // an AI app's connection, see Mcp: answers on stdout, no window
        Data.Upgrade(); // not for --mcp: a packaged AI app can see an outdated private copy of the database, and must not write on connecting
        StartWithPopup = args.Contains("--popup");
        StartWithWarn = args.Contains("--warn"); // the agent: an app's time is up, see WarnWindow

        if (Package.IsStore && !StartWithPopup && !StartWithWarn && Agent.DownloadToo())
        {
            if (MessageBoxW(0, "The downloaded Sundial is still on this PC, and two copies can't record at the same time.\n\nUninstall the downloaded one, then open Sundial again. Your history comes along.\n\nOpen the list of installed apps?",
                    "Sundial", 0x44) == 6) // MB_YESNO | MB_ICONINFORMATION, IDYES
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true })?.Dispose();
            return 0;
        }

        // One UI process at a time. It owns two named events; the agent (or a second launch) sets one to wake it,
        // which shows the popup or dashboard instantly instead of starting a new process.
        // A copy opened on other data (SUNDIAL_DATA, see Data.Dir) runs beside the real one, under names nothing else sets.
        string own = Environment.GetEnvironmentVariable("SUNDIAL_DATA") is { Length: > 0 } ? ".Other" : "";
        _popup = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Sundial.App.Popup" + own, out bool first);
        _dashboard = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Sundial.App.Dashboard" + own);
        _warn = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Sundial.App.Warn" + own);
        if (!first)
        {
            AllowSetForegroundWindow(-1); // pass our right to take focus on to the running instance
            (StartWithWarn ? _warn : StartWithPopup ? _popup : _dashboard).Set();
            return 0;
        }

        // Opened from the Start menu or desktop: make sure tracking runs too (the agent ignores a second launch anyway).
        var agentExe = Path.Combine(AppContext.BaseDirectory, "Sundial.Agent.exe");
        if (Agent.IsPaused() == null && File.Exists(agentExe))
        {
            using var agent = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(agentExe) { UseShellExecute = false });
            // Its window comes once the database is ready, history from the download included; a page opened sooner would find no tables.
            // If it ends right away with 0, another one is just starting: that one's window counts too.
            for (int i = 0; i < 1200 && agent != null && Agent.IsPaused() == null && (!agent.HasExited || agent.ExitCode == 0 && i < 100); i++) Thread.Sleep(50);
        }

        // Drawn without the graphics card: its driver takes about 100 MB and 45 threads, and mostly still pages gain nothing from it.
        AppBuilder.Configure<App>().UsePlatformDetect().With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] }).StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        return 0;
    }

    // Called once the UI is up.
    public static void Listen() => new Thread(() =>
    {
        WaitHandle[] wake = [_popup, _dashboard, _warn];
        while (true)
        {
            int which = WaitHandle.WaitAny(wake);
            Dispatcher.UIThread.Post(() => { if (which == 0) App.ShowPopup(); else if (which == 1) App.ShowDashboard(); else App.ShowWarn(); });
        }
    }) { IsBackground = true, Name = "wake" }.Start();

    [LibraryImport("user32.dll")] private static partial int AllowSetForegroundWindow(int pid);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int MessageBoxW(nint owner, string text, string title, uint type);
}

internal static class SelfTest
{
    public static int Run()
    {
        // A failed check is named by its line here, so a failure on another machine says where to look.
        var failed = new List<int>();
        void Check(bool pass, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) { if (!pass) failed.Add(line); }

        var day = new DateTime(2026, 3, 10);
        var h = new double[24];
        var added = Data.AddToHours(day.AddHours(9.5), day.AddHours(11.25), day, h);
        Check(h[9] == 30 && h[10] == 60 && h[11] == 15 && added == 105);

        // Timeline: one app's back-to-back stretches join; a real gap, or another app, keeps them apart.
        var t9 = day.AddHours(9);
        var merged = Data.Merge([new(t9, t9.AddMinutes(10), "Zen", "Other"), new(t9.AddSeconds(602), t9.AddMinutes(20), "Zen", "Other"),
            new(t9.AddMinutes(20), t9.AddMinutes(25), "Code", "Productivity"), new(t9.AddMinutes(30), t9.AddMinutes(31), "Code", "Productivity")]);
        Check(merged.Count == 3 && merged[0].End == t9.AddMinutes(20) && merged[2].Start == t9.AddMinutes(30));

        // Its line: on whole minutes, within the hours shown, back to the minute held when the pointer leaves, and gone on another day.
        var strip = new Timeline();
        DateTime? on = null;
        strip.Moved += t => on = t;
        strip.Show(merged, day);
        strip.Point(t9.AddSeconds(150));
        bool line1 = on == t9.AddMinutes(2);
        strip.Point(null);
        strip.Step(1);
        line1 &= on == t9;
        strip.Step(15);
        strip.Point(t9.AddHours(2));
        line1 &= on == t9.AddHours(2);
        strip.Point(null);
        strip.Show(merged, day);
        line1 &= on == t9.AddMinutes(15) && strip.At == on;
        strip.Step(9999);
        line1 &= on == t9.AddMinutes(179);
        strip.ToEnd(true);
        line1 &= on == t9.AddMinutes(30);
        strip.Point(DateTime.Now.AddHours(1)); // still to come
        line1 &= on == t9.AddMinutes(30);
        strip.Show(merged, day.AddDays(-1));
        Check(line1 && strip.At == null);
        var quiet = new MinuteData(null, null, 0.1, 0.5, null, null, null);
        Check(MainWindow.Words(t9.AddMinutes(3), quiet with { App = "Zen", Site = "github.com" }, merged, [new(t9.AddMinutes(1.5), TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(25), 0, false, [])],
                  [new(t9.AddMinutes(4), "cpu", "Your PC is busy", "")]) == ("Zen · github.com", "Focus session, minute 2 of 25 · 09:04 Your PC is busy · In front 09:00 – 09:20, 20m")
              && MainWindow.Words(t9.AddMinutes(27), quiet, merged, [], []) == ("Away from the PC", "") && MainWindow.Words(t9.AddMinutes(27), quiet with { Mem = null }, merged, [], []).App == "Nothing recorded");

        Array.Clear(h);
        added = Data.AddToHours(day.AddHours(-1), day.AddHours(0.5), day, h); // started the evening before
        Check(h[0] == 30 && added == 30);

        Array.Clear(h);
        Check(Data.AddToHours(day.AddHours(23.5), day.AddHours(25), day, h) == 30 && h[23] == 30); // runs past midnight

        // Categories: browser time on a site moves to the site's category; a choice made on the Apps page wins.
        var none = new Dictionary<string, string>();
        Check(Categories.ForApp(@"C:\x\Code.exe", "Visual Studio Code", none) == "Productivity"
              && Categories.ForApp(@"D:\Steam\steamapps\common\Hades\Hades.exe", "Hades", none) == "Games"
              && Categories.ForApp(@"C:\x\Code.exe", "Code", new Dictionary<string, string> { [Categories.AppKey(@"C:\x\Code.exe")] = "Games" }) == "Games");
        // A custom category can be chosen; once deleted, its apps read "Other" until the next load drops the choice.
        var study = new Dictionary<string, string> { [Categories.AppKey(@"C:\x\Anki.exe")] = "Study" };
        Categories.SetCustom([("Study", "#4FA3C7")]);
        Check(Categories.ForApp(@"C:\x\Anki.exe", "Anki", study) == "Study" && Categories.All[^1].Name == "Other" && Categories.IsCustom("study"));
        Categories.SetCustom([]);
        Check(Categories.ForApp(@"C:\x\Anki.exe", "Anki", study) == "Other");
        // A built-in category given its own color keeps its name and place.
        Categories.SetCustom([], new Dictionary<string, string> { ["Games"] = "#123456" });
        Check(Categories.Hex(Categories.ColorOf("games")) == "#123456" && Categories.IsRecolored("Games") && !Categories.IsCustom("Games")
              && Categories.All.Count == CategoryRules.Builtin.Length);
        Categories.SetCustom([]);
        Check(!Categories.IsRecolored("Games") && Categories.Hex(Categories.ColorOf("Games")) != "#123456");
        var split = Categories.Split(
            [new AppUsage(1, "Zen", null, TimeSpan.FromMinutes(60), null, "Other", true), new AppUsage(2, "Code", null, TimeSpan.FromMinutes(30), null, "Productivity")],
            [new SiteUsage("YouTube", TimeSpan.FromMinutes(40), "Entertainment")]);
        Check(split.SequenceEqual([("Entertainment", TimeSpan.FromMinutes(40)), ("Productivity", TimeSpan.FromMinutes(30)), ("Other", TimeSpan.FromMinutes(20))]));

        // Network: the verdict blames the right link, and only outside addresses count as internet.
        var good = new NetCheck(true, 866, new(90, "5 GHz"), false, new(2, 1, 0), new(15, 2, 0), 20, 400, 50, 30, 300);
        string V(NetCheck c) => Net.Judge(c).Verdict;
        Check(V(good) == "Your connection is steady"
              && V(good with { WifiInfo = new(30, "5 GHz") }) == "Your Wi-Fi signal is weak"
              && V(good with { Router = new(60, 20, 0), Internet = new(140, 40, 0) }) == "The slow part is inside your home"
              && V(good with { Internet = new(180, 5, 0) }) == "The slow part is after your router"
              && V(good with { Internet = new(180, 5, 0), Vpn = true }) == "Your VPN may be slowing you down"
              && V(good with { Router = null, Internet = new(180, 5, 0) }) == "The internet is slow to answer"
              && V(good with { DnsMs = 180 }) == "Sites are slow to start loading"
              && V(good with { BusyPing = 200 }) == "Games and calls will lag during downloads"
              && V(good with { Wifi = false, WifiInfo = null, LinkMbps = 100, Down = 94 }) == "Your cable connection is capped at 100 Mbps"
              && V(good with { LinkMbps = 144, Down = 80 }) == "Your Wi-Fi link is the limit"
              && V(good with { Internet = null, Down = null }) == "Your router works, but the internet doesn't"
              && V(good with { Down = null, Up = null }) == "Your connection is steady"
              && Net.Stats([10, 20, 12], 4) == new PingStats(12, 9, 0.25));
        // Why is it slow: blames the right part, names the program behind it, and stays quiet about a PC that is fine.
        var chat = new SlowApp("Chat", "chat.exe", false, 0.05, 6L << 30, 0, 0.01);
        var calm = new SlowCheck(0.1, 1.2, 8, 16, 0.05, 0.1, [chat], [], 60, 60, false, 200L << 30, 500L << 30, TimeSpan.FromDays(1));
        string S(SlowCheck c) => Slow.Judge(c).Verdict;
        const string fine = "Nothing is slowing your PC down right now";
        Check(S(calm) == fine && S(calm with { MemUsed = 15 }) == "Your memory is almost full"
              && S(calm with { Cpu = 0.95 }) == "Your processor is working flat out"
              && S(calm with { Cpu = 0.95, Speed = 0.4 }) == "Your processor is running below its normal speed" && S(calm with { Speed = 0.4 }) == fine
              && S(calm with { DiskBusy = 0.97 }) == "Your disk can't keep up" && S(calm with { Gpu = 0.98 }) == "Your graphics card is working flat out"
              && S(calm with { Cpu = 0.95, Hung = [chat] }) == "Chat isn't responding" && S(calm with { CpuTemp = 96 }) == "Your PC is running hot"
              && S(calm with { SysFree = 5L << 30 }) == "Your Windows drive is almost full" && S(calm with { Saver = true }) == "Battery saver is on"
              && S(calm with { Up = TimeSpan.FromDays(30) }) == fine && S(calm with { DiskBusy = null, Gpu = null, Speed = null, CpuTemp = null, GpuTemp = null }) == fine
              && Slow.Judge(calm with { MemUsed = 15 }).Findings[0] is { App: { Name: "Chat" }, Detail: var why } && why.Contains("6.0 GB"));
        // Battery: a drop goes to the apps in front by time, the part with nobody there is "away", and charging counts for nothing.
        var (lost, idle, drain) = BatteryUse.Split([new(t9, 80, false), new(t9.AddMinutes(20), 70, false), new(t9.AddMinutes(30), 70, true), new(t9.AddMinutes(60), 90, false), new(t9.AddMinutes(70), 86, false)],
            [(t9.AddMinutes(-5), t9.AddMinutes(10), "Browser", null), (t9.AddMinutes(10), t9.AddMinutes(15), "Chat", null), (t9.AddMinutes(30), t9.AddMinutes(50), "Game", null), (t9.AddMinutes(60), t9.AddMinutes(70), "Chat", null)]);
        Check(Math.Abs(lost - 14) < 1e-9 && Math.Abs(idle - 2.5) < 1e-9 && drain is [{ Name: "Chat" } c0, { Name: "Browser" } c1] && Math.Abs(c0.Percent - 6.5) < 1e-9 && c0.Time == TimeSpan.FromMinutes(15) && Math.Abs(c1.Percent - 5) < 1e-9);
        Check(BatteryUse.HealthText(new(50_000, 43_900, 212)) == "88% of new · 212 charges" && BatteryUse.HealthText(new(50_000, 51_000, 0)) == "100% of new" && BatteryUse.HealthText(null) == "–");
        // Startup: Windows' on/off mark, and the program inside a command.
        Check(Startup.IsOn(null) && Startup.IsOn([6, 0]) && !Startup.IsOn([3, 0]) && Startup.IsOn(Startup.Mark(true, day)) && !Startup.IsOn(Startup.Mark(false, day)) && Startup.Mark(false, day).Length == 12
              && Startup.Exe("\"C:\\a b\\x.exe\" --min") == @"C:\a b\x.exe" && Startup.Exe(@"C:\a b\x.exe -s") == @"C:\a b\x.exe" && Startup.Exe("nothing") == null && Startup.Exe("\"") == null);
        Check(Ui.Days(LimitPlan.EveryDay) == "every day" && Ui.Days(62) == "Mon to Fri" && Ui.Days(1 << (int)DayOfWeek.Wednesday) == "Wed");
        bool Out(string a) => Address.IsOutside(System.Net.IPAddress.Parse(a).GetAddressBytes());
        Check(Out("1.1.1.1") && Out("172.32.0.5") && Out("2606:4700::1111") && Out("::ffff:1.1.1.1")
              && !Out("192.168.1.1") && !Out("172.20.0.5") && !Out("::1") && !Out("::ffff:10.0.0.1") && !Out("fe80::1") && !Out("fd00::1") && !Out("239.255.255.250"));
        var speeds = Net.Speeds("1000 7:1250000:125000 4294967295:125000:0 junk");
        Check(speeds.Count == 2 && speeds[7] == (10, 1) && speeds[4] == (1, 0) && Net.Speeds("").Count == 0);

        // MCP: the handshake, the tool list, and no reply or a clear refusal for the rest.
        string Rpc(string line) => Mcp.Answer(line) ?? "";
        Check(Rpc("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""").Contains("\"protocolVersion\":\"2025-03-26\"")
              && Rpc("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"1999-01-01"}}""").Contains("\"protocolVersion\":\"2025-11-25\"")
              && Rpc("""{"jsonrpc":"2.0","method":"notifications/initialized"}""") == ""
              && Rpc("""{"jsonrpc":"2.0","id":"a","method":"tools/list"}""") is var list && list.Contains("\"id\":\"a\"") && list.Contains("\"name\":\"screen_time\"") && list.Contains("\"name\":\"what_changed\"") && list.Contains("\"readOnlyHint\":true")
              && Rpc("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"delete_everything"}}""").Contains("\"isError\":true")
              && Rpc("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"screen_time","arguments":{"days":500}}}""").Contains("\"isError\":true")
              && Rpc("""{"jsonrpc":"2.0","id":4,"method":"resources/list"}""").Contains("-32601") && Rpc("not json").Contains("-32700") && Rpc("""{"id":1,"id":2,"method":"ping"}""").Contains("-32700"));
        // Change tools exist only when allowed, and refuse what they can't make sense of before touching anything.
        string Chg(string line) => Mcp.Answer(line, changes: true) ?? "";
        const string limit = """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"set_limit","arguments":""";
        Check(!Rpc("""{"jsonrpc":"2.0","id":"a","method":"tools/list"}""").Contains("set_limit") && Rpc(limit + """{"app":"x","minutes_a_day":30}}}""").Contains("no tool named set_limit")
              && Chg("""{"jsonrpc":"2.0","id":"a","method":"tools/list"}""") is var all && all.Contains("\"name\":\"set_limit\"") && all.Contains("\"name\":\"focus_session\"") && all.Contains("\"readOnlyHint\":false")
              && Chg(limit + """{"app":"x","minutes_a_day":5000}}}""").Contains("from 0 to 1440") && Chg(limit + """{"app":"x","category":"y","minutes_a_day":30}}}""").Contains("not both")
              && Chg(limit + """{"minutes_a_day":30}}}""").Contains("not both"));
        string[] names = ["Code Editor", "Code", "Chat", "Racing Game"];
        string Bad(string wanted) { try { return Mcp.Pick(names, wanted, "app"); } catch (ArgumentException e) { return "! " + e.Message; } }
        Check(Mcp.Pick(names, "code", "app") == "Code" && Mcp.Pick(names, "racing", "app") == "Racing Game" && Bad("c").StartsWith("! Several") && Bad("Paint").StartsWith("! There is no app"));
        var d1 = new DateTime(2026, 3, 10);
        Check(Mcp.Range(null, d1) == (d1, 1)
              && Mcp.Range(System.Text.Json.Nodes.JsonNode.Parse("""{"from":"2026-03-01","days":7}""")!.AsObject(), d1) == (new DateTime(2026, 3, 1), 7));

        // What changed: the words on the page, a chart that keeps a small move small, and an answer for AI apps that is cut to size and never says where a program lives.
        var driver = new Change(d1, "driver", "Graphics", "1.2", Folder: @"C:\Secret", DayOnly: true);
        var moved = new Shift("memory", "Memory use went up", "percent", d1, 40, 44, true, [(d1.AddDays(-1), 40), (d1, 44)], [new("Chat", "It grew.", true)]);
        Check(ChangesPage.What(driver) == "New driver" && ChangesPage.What(driver with { Kind = "crash", Count = 3 }) == "Crashed 3 times" && ChangesPage.What(driver with { Kind = "crash", Count = 2 }) == "Crashed twice"
              && ChangesPage.Value(58.3, "percent") == "58%" && ChangesPage.Value(61.8, "celsius") == "62°C" && ChangesPage.Value(0.14, "count") == "0.1"
              && ShiftLine.Range(moved) == (32, 52) && ShiftLine.Range(moved with { Unit = "count", Before = 0, After = 4 }) == (0, 44));
        var told = Mcp.ChangesOf(new([], 14, [moved], [new(d1.AddHours(9), "crash", "Chat", "", "chat.exe", Count: 3), driver, driver with { At = d1.AddDays(-1) }, driver with { At = d1.AddDays(-9) }]), d1.AddDays(-1), most: 2);
        Check((int?)told["older_changes_left_out"] == 1 && told["changes"] is JsonArray { Count: 2 } rows && (string?)rows[0]!["time"] == "2026-03-10 09:00" && (string?)rows[1]!["time"] == "2026-03-10"
              && (string?)told["moved"]![0]!["suspects"]![0]!["name"] == "Chat" && !told.ToJsonString().Contains("Secret")
              && Rpc("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"what_changed","arguments":{"days":61}}}""").Contains("from 1 to 60"));

        Check(TestPage.FpsNote(72.4, 64) == "72 fps · up 8" && TestPage.FpsNote(60, 71.2) == "60 fps · down 11" && TestPage.FpsNote(60.2, 59.9) == "60 fps · same as before"
              && TestPage.FpsNote(90, null) == "90 fps" && TestPage.FpsNote(null, 60) == ""
              && NetRow.Size(500_000) == "<1 MB" && NetRow.Size(340 * 1048576.0) == "340 MB" && NetRow.Size(1.5 * (1 << 30)) == "1.5 GB");

        // The lines Settings gives to connect an AI app: the settings-file entry must be JSON that gives the path back unchanged.
        const string exe = @"C:\Users\Ann O'Neil\AppData\Local\Programs\Sundial\Sundial.exe";
        var entry = JsonNode.Parse(SettingsPage.McpSetup(exe, changes: true, json: true))!["mcpServers"]!["sundial"]!;
        Check((string?)entry["command"] == exe && entry["args"]!.ToJsonString() == """["--mcp","--allow-changes"]"""
              && JsonNode.Parse(SettingsPage.McpSetup(exe, false, true))!["mcpServers"]!["sundial"]!["args"]!.ToJsonString() == """["--mcp"]"""
              && SettingsPage.McpSetup(exe, false, false) == $"claude mcp add sundial -- \"{exe}\" --mcp" && SettingsPage.McpSetup(exe, true, false).EndsWith(" --mcp --allow-changes"));
        // Update check: only a release that is newer counts, and 0.10 is newer than 0.9.
        Version? New(string address, string mine) => SettingsPage.Newer(address, Version.Parse(mine));
        Check(New("https://github.com/x/y/releases/tag/v0.6.0", "0.5.0.0") == new Version(0, 6, 0) && New("https://github.com/x/y/releases/tag/v0.10.0", "0.9.0.0") != null
              && New("https://github.com/x/y/releases/tag/v0.5.0", "0.5.0.0") == null && New("https://github.com/x/y/releases/tag/v0.4.0", "0.5.0.0") == null
              && New("https://github.com/x/y/releases", "0.5.0.0") == null && New("https://github.com/x/y/releases/tag/vnext", "0.5.0.0") == null);

        // System history: 5-minute averages, peak with its time; GPU missing on some samples doesn't drag the average down.
        var d0 = new DateTime(2026, 3, 10);
        var sys = Data.SummarizeSystem(d0, [(d0.AddHours(9), 0.2, 0.5, null), (d0.AddHours(9).AddSeconds(30), 0.4, 0.5, 0.3), (d0.AddHours(14), 0.9, 0.7, 0.1)]);
        Check(sys.Points.Count == 2 && Math.Abs(sys.Points[0].Cpu - 0.3) < 1e-9 && sys.Points[0].Gpu == 0.3
              && sys.Cpu!.Peak == 0.9 && sys.Cpu.PeakAt == d0.AddHours(14) && Math.Abs(sys.Gpu!.Average - 0.2) < 1e-9);

        // Temperatures: GPUs first, the latest reading and the peak with its time.
        var temps = Data.SummarizeTemps(d0, [("drive", "SSD", d0.AddHours(9), 40), ("gpu", "RTX", d0.AddHours(9), 50), ("gpu", "RTX", d0.AddHours(10), 70), ("gpu", "RTX", d0.AddHours(11), 60)]);
        Check(temps.Count == 2 && temps[0].Name == "RTX" && temps[0].Latest == 60 && temps[0].Summary.Peak == 70
              && temps[0].Summary.PeakAt == d0.AddHours(10) && temps[0].Summary.Average == 60 && temps[0].Points.Count == 3);

        // Focus: a 1-minute gap in Zen stays one stretch; Discord then Zen are 2 switches; a 10-minute break isn't a switch.
        var f = Data.FocusOf([("Zen", d0.AddHours(9), d0.AddHours(9.5)), ("Zen", d0.AddHours(9.5).AddMinutes(1), d0.AddHours(10)),
            ("Discord", d0.AddHours(10), d0.AddHours(10.1)), ("Zen", d0.AddHours(10.1), d0.AddHours(10.3)), ("Code", d0.AddHours(10.5), d0.AddHours(11))]);
        Check(f.Switches == 2 && f.LongestApp == "Zen" && f.Longest == TimeSpan.FromMinutes(60) && f.LongestAt == d0.AddHours(9) && f.BestHour == 9);
        // Passing through Explorer for 2 seconds on the way back to Zen: no switch, one stretch.
        var g = Data.FocusOf([("Zen", d0.AddHours(9), d0.AddHours(9.5)), ("Explorer", d0.AddHours(9.5), d0.AddHours(9.5).AddSeconds(2)), ("Zen", d0.AddHours(9.5).AddSeconds(2), d0.AddHours(10))]);
        Check(g.Switches == 0 && g.Longest == TimeSpan.FromMinutes(60));

        Check(YearPage.Streak([0, 5, 60, 0, 1, 2, 3, 0.5]) == 3 && YearMap.Level(0.5) == 0 && YearMap.Level(30) == 1 && YearMap.Level(400) == 4);

        // Hover: the nearest point within 6 minutes, none in a gap; temperatures read back in degrees.
        List<(TimeSpan, double)> line = [(TimeSpan.FromHours(9), 0.5), (TimeSpan.FromHours(9.1), 0.6)];
        Check(DayLine.Nearest(line, TimeSpan.FromHours(9.08)) == 1 && DayLine.Nearest(line, TimeSpan.FromHours(12)) == null
              && new DayLine { Unit = "celsius" }.Label(0.5) == "60°" && new DayLine().Label(0.42) == "42%");

        Check(Quit.Check());
        Check(Changes.Check());
        Check(Shifts.Check());

        Check(Data.Csv("Zen") == "Zen" && Data.Csv("a, \"b\"") == "\"a, \"\"b\"\"\"");

        Console.WriteLine(failed.Count == 0 ? "selftest ok" : $"selftest FAILED: Program.cs line {string.Join(", ", failed)}");
        return failed.Count == 0 ? 0 : 1;
    }
}
