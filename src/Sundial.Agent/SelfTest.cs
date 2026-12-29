namespace Sundial.Agent;

// Run with: Sundial.Agent.exe --selftest   (exit code 0 = all good)
internal static class SelfTest
{
    public static int Run()
    {
        var tmp = Directory.CreateTempSubdirectory("sundial-selftest-").FullName;
        try
        {
            var t0 = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);
            DateTime At(int min) => t0.AddMinutes(min);

            var tr = new Tracker();
            tr.Focus("a", At(0));
            tr.Focus("b", At(10));
            var s = tr.Drain(At(15));
            Check(s.SequenceEqual([new Session("a", At(0), At(10)), new Session("b", At(10), At(15))]), "app switch");

            // Last input at 9:20, noticed at 9:25, back at 9:40: the 20 idle minutes are not counted.
            tr.GoAway(At(20), At(25));
            tr.Focus("c", At(30)); // switching while away is remembered but not counted
            tr.ComeBack(At(40));
            s = tr.Drain(At(45));
            Check(s.SequenceEqual([new Session("b", At(15), At(20)), new Session("c", At(40), At(45))]), "idle");

            tr.SetPaused(true, At(50));
            tr.Focus("d", At(55));
            s = tr.Drain(At(60));
            Check(s.SequenceEqual([new Session("c", At(45), At(50))]), "pause");

            using (var st = new Store(Path.Combine(tmp, "t.db"), p => (p, null)))
            {
                st.Save([new Session("a", At(0), At(1))]);
                st.Save([new Session("a", At(1), At(2)), new Session("b", At(2), At(3))]);
                Check(st.SessionCount() == 2, "store merges a session split across flushes");
                st.SaveSites([new Session("YouTube", At(0), At(1))]);
                st.SaveSites([new Session("YouTube", At(1), At(2)), new Session("youtube", At(4), At(5))]);
                Check(st.SiteSessionCount() == 2, "site sessions merge too");
                st.SaveProjects([new Session("1", At(0), At(1))]);
                st.SaveProjects([new Session("1", At(1), At(2)), new Session("2", At(2), At(3))]);
                Check(st.ProjectSessionCount() == 2 && st.Projects().Count == 0, "project sessions merge too");


                // An app update moves it to a new versioned folder: still one app.
                st.Save([new Session(@"C:\Apps\Claude_18.1.0.0_x64__abc\claude.exe", At(5), At(6)),
                         new Session(@"C:\Apps\Claude_18.2.0.0_x64__abc\claude.exe", At(7), At(8))]);
                Check(st.AppCount() == 3, "versions of an app share one entry");

                // Focus: only the chosen apps are blocked, and the session is gone once ended.
                var f0 = DateTime.UtcNow.AddMinutes(-10); // shortcut: assumes the test doesn't run in the first 10 minutes after midnight
                var fid = st.StartFocus(f0, TimeSpan.FromMinutes(25), [1]); // app "a"
                st.FocusBlocked(fid);
                Check(st.ActiveFocus("a") is { BlocksName: "a", Blocked: 1 } fa && fa.PlanEnd - fa.Start == TimeSpan.FromMinutes(25)
                      && st.ActiveFocus("b") is { BlocksName: null } && st.ActiveFocus(null) != null, "focus blocks its apps only");
                st.EndFocus(fid, f0.AddMinutes(3));
                Check(st.ActiveFocus("a") == null && Math.Abs(st.FocusMinutesToday() - 3) < 0.01, "focus ends, and counts toward a focus goal");
                Check(FocusRule.Done(TimeSpan.FromMinutes(25), 1).Detail == "25m focused. Sundial kept 1 distraction away.", "focus summary");
            }
            // Category totals for limits: browser time on Netflix counts as Entertainment, the rest stays with the browser.
            using (var st = new Store(Path.Combine(tmp, "c.db"), p => (p, null)))
            {
                var mid = DateTime.Today.ToUniversalTime();
                st.Save([new Session(@"C:\x\zen.exe", mid.AddMinutes(1), mid.AddMinutes(61)), new Session(@"C:\x\Discord.exe", mid.AddMinutes(61), mid.AddMinutes(71))]);
                st.SaveSites([new Session("Netflix", mid.AddMinutes(1), mid.AddMinutes(41))]);
                var cats = st.TodayByCategory();
                Check(Math.Round(cats.GetValueOrDefault("Entertainment")) == 40 && Math.Round(cats.GetValueOrDefault("Other")) == 20
                      && Math.Round(cats.GetValueOrDefault("Communication")) == 10, "category totals");
            }
            // Open time: an app seen in back-to-back samples is one stretch; after a gap (agent not running) a new one starts.
            using (var st = new Store(Path.Combine(tmp, "o.db"), p => (p, null)))
            {
                var o0 = new DateTime(2026, 3, 10, 9, 0, 0, DateTimeKind.Utc);
                var gap = TimeSpan.FromSeconds(75);
                st.SaveOpen([@"C:\x\claude.exe", @"C:\x\zen.exe"], o0, gap);
                st.SaveOpen([@"C:\x\claude.exe", @"C:\x\claude.exe"], o0.AddSeconds(30), gap);
                st.SaveOpen([@"C:\x\claude.exe"], o0.AddSeconds(60), gap);
                st.SaveOpen([@"C:\x\claude.exe"], o0.AddMinutes(10), gap);
                Check(st.OpenSessionCount() == 3 && st.OpenMs() == 60_000, "open time");
                // Tray apps: matched by exe name, but not Windows' own programs or a name two apps share.
                st.Save([new Session(@"C:\Windows\explorer.exe", o0, o0.AddMinutes(1)), new Session(@"C:\a\Update.exe", o0.AddMinutes(1), o0.AddMinutes(2)),
                         new Session(@"C:\b\Update.exe", o0.AddMinutes(2), o0.AddMinutes(3))]);
                var byExe = st.AppsByExe();
                st.SaveSystem(o0, 0.25, 0.6, null);
                st.SaveSystem(o0.AddSeconds(30), 0.5, 0.61, 0.1);
                st.PruneSystem(o0.AddDays(90).AddSeconds(15)); // drops only the first
                Check(st.SystemCount() == 1, "system samples");
                st.SaveTemps(o0, [("gpu", "RTX", 50), ("drive", "SSD", 41)]);
                st.SaveTemps(o0, [("gpu", "RTX", 51)]); // same moment again: replaced, not doubled
                Check(st.TempCount() == 2, "temperatures");
                st.AddAlert("cpu", "Busy", "x");
                Check(st.AlertsSince(DateTime.UtcNow.AddMinutes(-1)) is [("cpu", "Busy", var sent)] && DateTime.UtcNow - sent < TimeSpan.FromMinutes(1)
                      && st.AlertsSince(DateTime.UtcNow.AddMinutes(1)).Count == 0, "alerts since");
                st.SaveProgramHour(o0, [("zen.exe", 0.1, 500L << 20), ("tiny.exe", 0, 1L << 20)]);
                st.SaveProgramHour(o0.AddSeconds(30), [("ZEN.exe", 0.3, 700L << 20), ("game.exe", 0, 1L << 20)],
                    new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["zen.exe"] = 0.05, ["game.exe"] = 0.6 });
                st.SaveProgramHour(o0.AddHours(1), [("zen.exe", 0.5, 100L << 20)]);
                Check(st.ProgramHour(o0, "zen.exe") is var (zc, zm, zg) && Math.Abs(zc - 0.4) < 1e-9 && zm == 700L << 20 && zg == 0.05
                      && st.ProgramHour(o0, "game.exe").Gpu == 0.6 // tiny in memory, but busy on the GPU: kept
                      && SystemStats.Pid("pid_4242_luid_0x00000000_0x0000D1A5_phys_0_eng_0_engtype_3D") == 4242 && SystemStats.Pid("total") == null
                      && st.ProgramHour(o0, "tiny.exe").Mem == 0 && st.ProgramSamples() == 3, "program hours");
                Check(byExe.GetValueOrDefault("CLAUDE.exe") == @"C:\x\claude.exe" && !byExe.ContainsKey("explorer.exe") && !byExe.ContainsKey("Update.exe"), "tray apps");
            }
            Check(Store.Key(@"C:\Users\u\AppData\Local\Discord\app-1.0.9271\Discord.exe") == @"C:\Users\u\AppData\Local\Discord\app-*\Discord.exe"
                  && Store.Key(@"C:\Program Files\Zen Browser\zen.exe") == @"C:\Program Files\Zen Browser\zen.exe", "app key");

            // WMI through raw COM: Windows' own namespace answers (proves the plumbing LibreHardwareMonitor's is read with);
            // a namespace that isn't there gives null, not an error.
            var wmiOk = false;
            var wmi = new Thread(() =>
            {
                Native.CoInitializeEx(0, 0);
                var cpus = Wmi.Query(@"root\cimv2", "SELECT Name, NumberOfCores FROM Win32_Processor", "Name", "NumberOfCores");
                wmiOk = cpus is [{ } c, ..] && c["Name"] is string { Length: > 0 } && c["NumberOfCores"] is double n && n >= 1
                        && Wmi.Query(@"root\NoSuchNamespace", "SELECT * FROM X", "Name") == null;
            });
            wmi.Start();
            wmi.Join();
            Check(wmiOk, "wmi");
            // The web server's tree: the CPU node found by its icon, its package temperature in either decimal style.
            var lhm = """
                {"Text":"Sensor","Children":[{"Text":"PC","Children":[
                  {"Text":"Intel Core i5-14400F","ImageURL":"images_icon/cpu.png","Children":[
                    {"Text":"Clocks","Children":[{"Text":"CPU Core #1","Value":"4700,0 MHz"}]},
                    {"Text":"Temperatures","Children":[{"Text":"CPU Core #1","Value":"51,0 °C"},{"Text":"CPU Package","Value":"55,0 °C"}]}]},
                  {"Text":"NVIDIA GeForce RTX 5060","ImageURL":"images_icon/nvidia.png","Children":[
                    {"Text":"Temperatures","Children":[{"Text":"GPU Core","Value":"47.0 °C"}]}]}]}]}
                """;
            Check(Temps.CpuFromJson(lhm) is [("cpu", "Intel Core i5-14400F", 55)], "cpu temperature from the web server");
            Check(Temps.PickCpu([("Core Max", 70), ("CPU Package", 64), ("CPU Core #1", 60)]) == 64
                  && Temps.PickCpu([("Core (Tctl/Tdie)", 55), ("CCD1 (Tdie)", 50)]) == 55
                  && Temps.PickCpu([("CPU Core #1", 48), ("CPU Core #2", 52)]) == 52, "cpu temperature pick");

            var hot = new TempWatch();
            var tt = new DateTime(2026, 3, 10, 12, 0, 0);
            List<(string, string, double)> gpuHot = [("gpu", "RTX", 88), ("drive", "SSD", 50)];
            Check(hot.Sample(gpuHot, tt).Count == 0 && hot.Sample(gpuHot, tt.AddMinutes(5)) is [{ Kind: "temp", Title: "GPU is running hot" }]
                  && hot.Sample(gpuHot, tt.AddMinutes(30)).Count == 0                                       // quiet
                  && hot.Sample([("gpu", "RTX", 60)], tt.AddHours(3)).Count == 0 && hot.Sample(gpuHot, tt.AddHours(3.05)).Count == 0, // cooled: starts over
                  "temperature alerts");
            Check(ReviewRule.Message(TimeSpan.FromHours(31), TimeSpan.FromHours(35)) is { Detail: var rv } && rv.StartsWith("31h 00m on the PC last week, 4h 00m less")
                  && ReviewRule.Message(TimeSpan.FromMinutes(20), TimeSpan.FromHours(30)) == null
                  && ReviewRule.Message(TimeSpan.FromHours(10), TimeSpan.Zero)!.Value.Detail == "10h 00m on the PC last week. Open Sundial to see what changed.", "weekly review");
            var winApp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Check(LimitRule.ShouldBlock(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30), true, @"C:\Program Files\Zen Browser\zen.exe")
                  && !LimitRule.ShouldBlock(TimeSpan.FromMinutes(29), TimeSpan.FromMinutes(30), true, @"C:\Program Files\Zen Browser\zen.exe")
                  && !LimitRule.ShouldBlock(TimeSpan.FromMinutes(40), TimeSpan.FromMinutes(30), false, @"C:\Program Files\Zen Browser\zen.exe")
                  && !LimitRule.ShouldBlock(TimeSpan.FromHours(5), TimeSpan.FromMinutes(30), true, winApp), "limit blocking");
            // Blocked hours: overnight ones belong to the evening they start on; 2026-12-04 is a Friday.
            var fri = new DateTime(2026, 12, 4);
            int friday = 1 << (int)DayOfWeek.Friday;
            Check(LimitPlan.BlockedUntil(fri.AddHours(23), 23 * 60, 7 * 60, friday) == fri.AddHours(31) && LimitPlan.BlockedUntil(fri.AddHours(30.9), 23 * 60, 7 * 60, friday) == fri.AddHours(31)
                  && LimitPlan.BlockedUntil(fri.AddHours(31), 23 * 60, 7 * 60, friday) == null && LimitPlan.BlockedUntil(fri.AddHours(6), 23 * 60, 7 * 60, friday) == null
                  && LimitPlan.BlockedUntil(fri.AddHours(47.5), 23 * 60, 7 * 60, friday) == null && LimitPlan.BlockedUntil(fri.AddHours(12), 9 * 60, 17 * 60, LimitPlan.EveryDay) == fri.AddHours(17)
                  && LimitPlan.BlockedUntil(fri.AddHours(17), 9 * 60, 17 * 60, LimitPlan.EveryDay) == null, "blocked hours");
            var grace = new BlockGrace();
            var g0 = new DateTime(2026, 12, 5, 20, 0, 0);
            Check(grace.Step("zen", true, g0) == (true, false) && grace.Step("zen", true, g0.AddMinutes(1)) == (false, false)
                  && grace.Step("zen", true, g0.AddMinutes(2)) == (false, true)                     // warned, then blocked after 2 minutes
                  && grace.Step("zen", false, g0.AddMinutes(3)) == (false, false)                   // unblocked for a while
                  && grace.Step("zen", true, g0.AddMinutes(20)) == (true, false), "block grace");  // a fresh warning when it applies again
            // Test tab: what held a program back, from its samples.
            BenchSample S(double t, double core, double? gpu, double mem = 12, double? cpuT = 70) =>
                new(t, core * 0.5, core, 1.0, core * 0.3, gpu, gpu, mem, 32, 4, cpuT, 70, 60);
            var gpuBound = Enumerable.Range(1, 60).Select(t => S(t, 0.5, 0.97)).ToList();
            var cpuBound = Enumerable.Range(1, 60).Select(t => S(t, 0.95, 0.6, mem: 30.5)).ToList();
            var (v1, f1) = BenchRule.Analyze(gpuBound, 72, 60);
            var (v2, f2) = BenchRule.Analyze(cpuBound, null, null);
            Check(v1 == "72 fps on average, limited by the graphics card" && f1[0].Level == "limit" && f1.Any(x => x.Title == "Enough memory")
                  && f1.Any(x => x.Title == "Temperatures were fine") && v2 == "Limited by the processor" && f2.Any(x => x.Title == "Memory is nearly full"), "bench analysis");
            var warm = Enumerable.Range(1, 60).Select(t => S(t, 0.5, 0.5, cpuT: 95)).ToList();
            Check(BenchRule.Analyze(warm, 120, 40).Findings.Select(x => x.Title).SequenceEqual(["Nothing was maxed out", "Enough memory", "The processor ran hot", "It stutters"]), "bench heat and stutter");
            var stamps = Enumerable.Range(0, 601).Select(i => i * 166_667L).ToList(); // 60 fps for 10 s
            stamps.Add(stamps[^1] + 1_000_000); // one 100 ms hitch
            Check(BenchRule.Fps(stamps) is ({ } fp, { } onePct) && Math.Abs(fp - 59.4) < 0.5 && Math.Abs(onePct - 60) < 1 && BenchRule.Fps([1, 2]) == (null, null), "fps from frame times");
            Check(BenchRule.LastSecond(stamps, stamps.Max() + 5_000_000) is 55 && BenchRule.LastSecond(stamps, stamps.Max() + 40_000_000) == 0 && BenchRule.LastSecond([], 0) == null, "fps of the latest second");
            // Network meter: process, size, remote and own address; home traffic doesn't count.
            byte[] Net(byte[] remote, byte[] own) => [7, 0, 0, 0, 0xDC, 5, 0, 0, .. remote, .. own, 0, 0, 0, 0];
            byte[] own4 = [192, 168, 1, 5], own6 = [0x20, 1, .. new byte[14]];
            Check(NetMeter.Read(11, Net([1, 1, 1, 1], own4)) == (7u, 1500u, true) && NetMeter.Read(42, Net([1, 1, 1, 1], own4)) == (7u, 1500u, false)
                  && NetMeter.Read(59, Net(own6, own6)) == (7u, 1500u, true) && NetMeter.Read(11, Net([192, 168, 1, 1], own4)) == null
                  && NetMeter.Read(12, Net([1, 1, 1, 1], own4)) == null && NetMeter.Read(27, Net([1, 1, 1, 1], own4)) == null, "network meter");

            Check(GoalRule.Reached(180, 180) && !GoalRule.Reached(179.5, 180) && !GoalRule.Reached(10, 0)
                  && GoalRule.Message("category", "Productivity", 180).Title == "Goal reached: 3h 00m of Productivity"
                  && GoalRule.Message("focus", "", 60).Title == "Goal reached: 1h 00m of focus", "goals");

            List<(long, string[])> projects = [(1, ProjectRule.Keywords(" sundial , ")), (2, ProjectRule.Keywords("Uni, canvas"))];
            Check(ProjectRule.Match(projects, "Program.cs - Sundial - Visual Studio Code", "Code", null) == 1
                  && ProjectRule.Match(projects, "Week 3", "zen", "Canvas") == 2 && ProjectRule.Match(projects, "", "Discord", null) == null
                  && ProjectRule.Keywords(" a,, b ").SequenceEqual(["a", "b"]), "projects from keywords");

            Check(WatchRule.DiskLow(5L << 30, 100L << 30) && !WatchRule.DiskLow(15L << 30, 100L << 30) && !WatchRule.DiskLow(50L << 30, 1000L << 30)
                  && WatchRule.DiskLow(19L << 30, 1000L << 30) && WatchRule.Disk(@"C:\", 5L << 30, 100L << 30).Title == "C: is almost full"
                  && WatchRule.Disk(@"C:\", 5L << 30, 100L << 30).Detail.StartsWith("5.0 GB free of 100 GB"), "disk space");
            Check(WatchRule.NewStartup(["HKCU Run\\Discord"], ["HKCU Run\\discord", "HKLM Run\\Evil", "HKCU Run\\Sundial"]).SequenceEqual(["HKLM Run\\Evil"])
                  && WatchRule.ProgramOf("\"C:\\A b\\x.exe\" --min") == @"C:\A b\x.exe" && WatchRule.ProgramOf(@"C:\x\y.EXE /s") == @"C:\x\y.EXE"
                  && WatchRule.Startup("Startup folder\\Notes.lnk", @"C:\n.lnk").Title == "Notes now starts with Windows", "startup programs");
            Check(WatchRule.AppName("C:#Program Files#Discord#Discord.exe") == "Discord" && WatchRule.AppName("Microsoft.WindowsCamera_8wekyb3d8bbwe") == "WindowsCamera"
                  && WatchRule.Device("webcam", "Zoom").Title == "Zoom is using your camera", "camera and microphone");

            Check(!WatchRule.RemoteTurnedOn(null, false) && WatchRule.RemoteTurnedOn(null, true) && WatchRule.RemoteTurnedOn("0", true)
                  && !WatchRule.RemoteTurnedOn("1", true) && WatchRule.RemoteConnected(new DateTime(2026, 1, 1, 9, 5, 0)).Detail.Contains("09:05"), "remote access");
            Check(WatchRule.Protection("antivirus", 0) == null && WatchRule.Protection("firewall", 1) == null
                  && WatchRule.Protection("firewall", 2)?.Title == "The firewall is off" && WatchRule.Protection("antivirus", 3)?.Kind == "protection", "protection off");

            const long M = 1L << 20;
            var climb = Enumerable.Range(0, 12).Select(i => (800 * M + i * 120 * M, 1)).ToList();         // 0.8 -> 2.1 GB, one process
            var saw = Enumerable.Range(0, 12).Select(i => ((i % 4 == 3 ? 800 : 800 + i * 150) * M, 1)).ToList(); // climbs, then drops back
            var tabs = climb.Select((x, i) => (x.Item1, 1 + i)).ToList();                                     // grows with more processes
            var small = Enumerable.Range(0, 12).Select(i => (200 * M + i * 20 * M, 1)).ToList();             // +220 MB only
            var leaks = new LeakWatch();
            var fired = Enumerable.Range(0, 12).SelectMany(i => leaks.Sample([("Game.exe", climb[i].Item1, 1)])).ToList();
            Check(LeakWatch.Leaking(climb) is ({ }, { }) && LeakWatch.Leaking(saw) == (null, null) && LeakWatch.Leaking(tabs) == (null, null)
                  && LeakWatch.Leaking(small) == (null, null) && LeakWatch.Leaking(climb.Take(11).ToList()) == (null, null)
                  && fired.Count == 1 && fired[0].Title == "Game.exe may be leaking memory" && fired[0].Detail.StartsWith("It grew from 800 MB to 1.8 GB")
                  && new LeakWatch().Sample([("vmmemWSL", 1, 1)]).Count == 0, "memory leak");

            var mon = new DateTime(2026, 12, 7, 10, 0, 0);
            Check(RestartRule.Uptime(13.9) == null && RestartRule.Uptime(14.2)?.Title == "Your PC hasn't restarted in 14 days"
                  && RestartRule.Uptime(15.5) == null && RestartRule.Uptime(17.1) != null && RestartRule.Uptime(18) == null
                  && RestartRule.Update(null, mon) == null && RestartRule.Update(mon, mon.AddHours(23)) == null
                  && RestartRule.Update(mon, mon.AddDays(1))?.Detail.Contains("since Monday") == true, "restart needed");

            var dw = new DiskWatch();
            var dt0 = new DateTime(2026, 12, 6, 12, 0, 0);
            var ioHeavy = new Dictionary<string, double> { ["Backup.exe"] = 40 << 20, ["Game.exe"] = 80 << 20, ["System"] = 90 << 20, ["Notes.exe"] = 1 << 20 };
            var hits = Enumerable.Range(0, 21).SelectMany(i => dw.Sample(ioHeavy, dt0.AddSeconds(30 * i), "Game.exe")).ToList();
            var dip = new DiskWatch();
            var dipped = Enumerable.Range(0, 21).SelectMany(i => dip.Sample(new Dictionary<string, double> { ["Backup.exe"] = i == 10 ? 1 << 20 : 40 << 20 }, dt0.AddSeconds(30 * i), null)).ToList();
            Check(hits.Count == 1 && hits[0].Title == "Backup.exe is reading and writing a lot" && hits[0].Detail.StartsWith("About 40 MB a second")
                  && dipped.Count == 0, "disk activity");
            // The I/O offsets read from the process list match what Windows reports for this process.
            var sampler = new ProcessSampler();
            File.WriteAllBytes(Path.Combine(tmp, "io.bin"), new byte[1 << 20]);
            sampler.Sample(DateTime.UtcNow);
            long listed = sampler.IoTotals.GetValueOrDefault(Environment.ProcessId, -1), direct = ProcessSampler.IoOf(System.Diagnostics.Process.GetCurrentProcess().Handle);
            Check(listed >= 1 << 20 && direct >= listed && direct - listed < 64 << 20, $"process I/O totals ({listed} vs {direct})");

            var d5 = new DateTime(2026, 12, 5);
            var kept = LimitRule.SaveStages(d5, new Dictionary<string, int> { [@"C:\x\Claude.exe"] = 2, ["category:Games"] = 3 });
            Check(LimitRule.LoadStages(kept, d5) is { Count: 2 } ks && ks[@"c:\x\claude.exe"] == 2 && ks["category:Games"] == 3
                  && LimitRule.LoadStages(kept, d5.AddDays(1)).Count == 0 && LimitRule.LoadStages(null, d5).Count == 0, "limit stages kept across restarts");
            Check(Program.TrayPath(@"{6D809377-6AF0-444B-8957-A3773F02200E}\NordVPN\NordVPN.exe") == Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\NordVPN\NordVPN.exe"
                  && Program.TrayPath(@"C:\x\a.exe") == @"C:\x\a.exe" && Program.TrayPath(@"{00000000-0000-0000-0000-000000000000}\a.exe") == null, "tray paths");

            // Sites from browser titles: the site name only.
            foreach (var (title, site) in new (string, string?)[]
            {
                ("(66) waliiidr - Twitch — Zen Browser", "Twitch"),
                ("(3) Some video - YouTube - Google Chrome", "YouTube"),
                ("Inbox (12) - me@example.com - Gmail — Mozilla Firefox", "Gmail"),
                ("python - How to sort - Stack Overflow - Personal - Microsoft\u200B Edge", "Stack Overflow"),
                ("GitHub - owner/repo: a thing — Zen Browser", "GitHub"),
                ("(5) Home / X - Google Chrome", "X"),
                ("Why is this : r/programming — Zen Browser", "Reddit"),
                ("A long article title | The Verge - Google Chrome", "The Verge"),
                ("example.com — Mozilla Firefox", "example.com"),
                ("New Tab — Zen Browser", null),
                ("Zen Browser", null),
                ("Secret - YouTube — Mozilla Firefox Private Browsing", null),
                ("Just a page title - Google Chrome", null),
                ("Caedrel - Twitch - Zen Browser", "Twitch"),
                ("Caedrel - Live on Twitch — Zen Browser", "Twitch"),
                ("Using Claude for code - Medium - Google Chrome", "Medium"),
                ("Opportunity Discovery Overview | HackerOne - Google Chrome", "HackerOne"),
            })
                Check(Sites.FromTitle(title) == site, $"site: {title} → {Sites.FromTitle(title) ?? "null"}");
            // Sites from the address bar: the site only, never the page.
            foreach (var (address, title, site) in new (string, string?, string?)[]
            {
                ("hackerone.com/opportunities/all", "Opportunity Discovery Overview | HackerOne - Google Chrome", "HackerOne"),
                ("https://www.youtube.com/watch?v=abc", null, "YouTube"),
                ("docs.google.com/spreadsheets/d/1x/edit", null, "Google Sheets"),
                ("https://www.google.com/search?q=sundial", null, "Google Search"),
                ("google.com/maps/place/x", null, "Google Maps"),
                ("mail.google.com/mail/u/0/#inbox", null, "Gmail"),
                ("zajel.najah.edu/servlet/home", "Zajel - NNU — Zen Browser", "najah.edu"),
                ("www.bbc.co.uk/news", null, "bbc.co.uk"),
                ("news.ycombinator.com", null, "ycombinator.com"),
                ("acme.atlassian.net/wiki/spaces/x", null, "Confluence"),
                ("192.168.1.1/admin", null, "192.168.1.1"),
                ("about:blank", null, null), ("chrome://newtab/", null, null), ("localhost:3000/x", null, null),
                ("how to sort a list", null, null), ("", null, null),
            })
                Check(Sites.FromAddress(address, title) == site, $"address: {address} → {Sites.FromAddress(address, title) ?? "null"}");

            // Private windows, in the browser's own language: Firefox by its title, Chrome by the name it gives screen readers.
            foreach (var window in new[] { "Bank — Mozilla Firefox Private Browsing", "Bank — Mozilla Firefox Privater Modus", "Bank — Navigation privée de Mozilla Firefox", "Приватный просмотр Mozilla Firefox",
                                      "Bank — Mozilla Firefox — tryb prywatny", "Bank — Mozilla Firefox-privénavigatie", "Bank — Zen Browser プライベートブラウジング" })
                Check(Sites.IsPrivate(window, gecko: true), "private: " + window);
            foreach (var window in new[] { "Bank — Mozilla Firefox", "Mozilla Firefox", "Download Mozilla Firefox — Mozilla Firefox", "(66) a - b — Zen Browser", "Seite – Mozilla Firefox", "Some other window", "" })
                Check(!Sites.IsPrivate(window, gecko: true), "not private: " + window);
            Check(!Sites.IsPrivate("Download Mozilla Firefox for Windows - Google Chrome"), "not private: Firefox's page in Chrome");
            foreach (var window in new[] { "Bank - Google Chrome (Incognito)", "Bank - Google Chrome (anonym)", "Bank - Google Chrome（シークレット モード）", "„Bank - Google Chrome“ (Inkognito)", "Bank - Brave (Private)", "Bank - Google Chrome Beta (Incognito)" })
                Check(Sites.IsPrivateName(window), "private name: " + window);
            foreach (var window in new[] { "Bank - Google Chrome", "Bank - Google Chrome - Sam (Work)", "Guide to Google Chrome (2026) - Google Chrome", null })
                Check(!Sites.IsPrivateName(window), "not a private name: " + window);

            Check(Sites.IsBrowser(@"C:\Program Files\Zen Browser\zen.exe") && !Sites.IsBrowser(@"C:\x\msedgewebview2.exe"), "browsers");
            Check(Sites.CategoryOf("youtube") == "Entertainment" && Sites.CategoryOf("nope") == null, "site category");

            // Store app logos: the plain variant nearest 64 px.
            Check(Icons.PickLogo(["AppList.png", "AppList.scale-200.png", "AppList.targetsize-64.png", "AppList.targetsize-64_altform-unplated.png",
                                  "AppList.targetsize-64_altform-lightunplated.png", "AppList.targetsize-16_altform-unplated.png", "AppListX.png"], "AppList")
                  == "AppList.targetsize-64_altform-unplated.png", "store logo pick");

            // Rows saved before keys existed are folded together on open, limits included.
            var vdb = Path.Combine(tmp, "v.db");
            new Store(vdb, p => (p, null)).Dispose();
            using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={vdb};Pooling=False"))
            {
                raw.Open();
                using var c = raw.CreateCommand();
                c.CommandText = """
                    INSERT INTO apps (id, path, name) VALUES (1, 'C:\W\Claude_1.0.0_x64\c.exe', 'Claude'), (2, 'C:\W\Claude_1.0.2_x64\c.exe', 'Claude');
                    INSERT INTO sessions (app_id, start_ms, end_ms) VALUES (1, 0, 10), (2, 20, 30);
                    INSERT INTO limits (app_id, minutes, alt_minutes, alt_days) VALUES (2, 60, 180, 127);
                    INSERT INTO block_hours (app_id, from_min, to_min, days) VALUES (2, 1380, 420, 62);
                    """;
                c.ExecuteNonQuery();
            }
            using (var st = new Store(vdb, p => (p, null)))
                Check(st.AppCount() == 1 && st.SessionCount() == 2 && st.LimitedPaths().Single() == @"C:\W\Claude_*_x64\c.exe"
                      && st.LimitStatus(@"C:\W\Claude_1.0.9_x64\c.exe") is { Limit.TotalMinutes: 180, Hours: (1380, 420, 62) } && st.LimitStatus(@"C:\x\none.exe") == null, "old versions merged on open");

            // Limits: warn 5 min before, then at the limit, then every 30 min over.
            var lim = TimeSpan.FromMinutes(45);
            Check(LimitRule.Stage(TimeSpan.FromMinutes(30), lim) == 0, "limit: early");
            Check(LimitRule.Stage(TimeSpan.FromMinutes(41), lim) == 1, "limit: warn");
            Check(LimitRule.Stage(TimeSpan.FromMinutes(45), lim) == 2, "limit: reached");
            Check(LimitRule.Stage(TimeSpan.FromMinutes(76), lim) == 3, "limit: still going");
            Check(LimitRule.Stage(TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10)) == 0, "limit: no warning for short limits");

            // Background CPU: alert only after 10 busy minutes, never for the app in front.
            var w = new ResourceWatch(new());
            var t = t0;
            List<Alert> got = [];
            for (int i = 0; i <= 20; i++, t = t.AddSeconds(30))
                got.AddRange(w.Sample([("miner.exe", 0.4, 1L << 20), ("game.exe", 0.6, 1L << 20)], t, "game.exe"));
            Check(got.Count == 1 && got[0].Kind == "cpu" && got[0].Title.StartsWith("miner.exe"), "cpu alert");
            got = w.Sample([("miner.exe", 0.05, 1L << 20)], t, null);
            Check(got.Count == 0, "cpu calm");

            // Memory: 3x a well-known baseline and over 1 GB.
            var mw = new ResourceWatch(new() { ["chrome.exe"] = new Baseline(1e9, 500) });
            Check(mw.Sample([("chrome.exe", 0, 2_000_000_000)], t0, null).Count == 0, "memory: 2x is fine");
            Check(mw.Sample([("chrome.exe", 0, 3_200_000_000)], t0, null).Count == 1, "memory: 3x alerts");

            Check(DayRule.IsHigh(TimeSpan.FromHours(6), TimeSpan.FromHours(4)) && !DayRule.IsHigh(TimeSpan.FromHours(4.5), TimeSpan.FromHours(4)), "day rule");

            // Memory Compression growing is Windows at work, not a leak; memory itself running low is what's worth saying,
            // after 5 minutes, naming the biggest programs, then quiet for 2 hours.
            var cw = new ResourceWatch(new() { ["Memory Compression"] = new Baseline(5e8, 500) });
            (string, double, long)[] heavy = [("Memory Compression", 0, 4_000_000_000), ("vmmemWSL", 0, 5_000_000_000), ("zen.exe", 0, 4_500_000_000), ("claude.exe", 0, 2_000_000_000), ("x.exe", 0, 1_000)];
            var lowGot = new List<Alert>();
            for (int i = 0; i <= 10; i++) lowGot.AddRange(cw.Sample(heavy, t0.AddSeconds(30 * i), null, (0.93, 32)));
            Check(lowGot.Count == 1 && lowGot[0].Title == "Memory is running low"
                  && lowGot[0].Detail.Contains("vmmemWSL 4.7 GB, zen 4.2 GB, claude 1.9 GB") && !lowGot[0].Detail.Contains("Compression"), "low memory");
            Check(cw.Sample(heavy, t0.AddMinutes(30), null, (0.93, 32)).Count == 0 && cw.Sample(heavy, t0.AddMinutes(31), null, (0.70, 32)).Count == 0, "low memory: quiet");

            // Sensitivity moves the thresholds both ways.
            var hw = new ResourceWatch(new() { ["chrome.exe"] = new Baseline(1e9, 500) }) { Limits = Thresholds.For("high") };
            Check(hw.Sample([("chrome.exe", 0, 2_100_000_000)], t0, null).Count == 1, "high: 2x memory alerts");
            var lw = new ResourceWatch(new() { ["chrome.exe"] = new Baseline(1e9, 500) }) { Limits = Thresholds.For("low") };
            Check(lw.Sample([("chrome.exe", 0, 3_200_000_000)], t0, null).Count == 0, "low: 3x memory is fine");
            Check(DayRule.IsHigh(TimeSpan.FromHours(5.1), TimeSpan.FromHours(4), Thresholds.High)
                  && !DayRule.IsHigh(TimeSpan.FromHours(6), TimeSpan.FromHours(4), Thresholds.Low), "day rule sensitivity");
            Check(Thresholds.For("nonsense") == Thresholds.Normal, "unknown level is normal");
            var custom = Thresholds.From(new Dictionary<string, string>
                { ["sensitivity"] = "custom", ["t.cpu.percent"] = "50", ["t.temp.cpu"] = "999", ["t.disk.gb"] = "x" });
            Check(custom.CpuBusy == 0.5 && custom.CpuTemp == 110 && custom.DiskFreeFloor == 20L << 30 && custom.CpuWindow == Thresholds.Normal.CpuWindow
                  && Thresholds.From(new Dictionary<string, string> { ["sensitivity"] = "high", ["t.cpu.percent"] = "50" }).CpuBusy == 0.10
                  && Thresholds.Normal.DiskIoRate == 30 << 20 && Thresholds.Normal.LimitWarn == TimeSpan.FromMinutes(5), "custom thresholds");
            var styles = new Dictionary<string, string> { ["style.cpu"] = "silent", ["style.day"] = "bogus", ["repeat.cpu"] = "60", ["repeat.day"] = "-5" };
            Check(AlertConfig.Style(styles, "cpu") == "silent" && AlertConfig.Style(styles, "day") == "banner" && AlertConfig.Style(styles, "leak") == "banner"
                  && AlertConfig.Repeat(styles, "cpu") == 60 && AlertConfig.Repeat(styles, "day") == 0, "alert style and repeat");
            Thresholds.Current = Thresholds.For("high");
            Check(LimitRule.Stage(TimeSpan.FromMinutes(56), TimeSpan.FromMinutes(60)) == 1 && RestartRule.Uptime(7.1) != null
                  && !WatchRule.DiskLow(15L << 30, 100L << 30), "rules follow the current thresholds");
            Thresholds.Current = Thresholds.Normal;

            var parts = Overlay.Parts(0.123, 0.99, (6.1, 8.0), 0.54, 71.4, null);
            Check(string.Join(" ", parts.Select(p => p.Item1 + " " + p.Item2)) == "CPU 12%  71° GPU 99% VRAM 76% RAM 54%"
                  && string.Join(" ", Overlay.Parts(0, null, (1.25, null), 0.5, null, null).Select(p => p.Item1 + " " + p.Item2)) == "CPU 0% VRAM 1.3 GB RAM 50%",
                  "overlay text");
            using (var vs = new SystemStats()) Check(vs.Vram() is null or { Used: >= 0 }, "vram reads or is absent");
            Check(CategoryRules.ForApp(@"C:\Games\steamapps\common\X\x.exe", "x", new Dictionary<string, string>()) == "Games", "overlay knows a game");
            using (var ot = new Temps(watchCpu: false))
            {
                Overlay.Show(true, ot);
                bool shown = Overlay.Visible;
                Overlay.Show(false, ot);
                Check(shown && !Overlay.Visible, "overlay shows and hides");
            }

            // Custom rules.
            var rw = new RuleWatch();
            Rule[] rules = [new(1, "screen", 240), new(2, "break", 60), new(3, "cpu", 80), new(4, "ram", 90)];
            var day = new DateTime(2026, 3, 10);
            List<Alert> Run(DateTime at, TimeSpan today, DateTime? since, double cpu, double ram) =>
                rw.Check(rules, at, day, today, since, cpu, "x.exe", ram, 1, 2, "y.exe");
            var t1 = day.ToUniversalTime().AddHours(12);
            Check(Run(t1, TimeSpan.FromHours(3), t1.AddMinutes(-30), 0.1, 0.5).Count == 0, "rules: calm");
            Check(Run(t1, TimeSpan.FromHours(4), null, 0.1, 0.5).Single().Title.StartsWith("Screen time"), "rules: screen once");
            Check(Run(t1.AddMinutes(1), TimeSpan.FromHours(5), null, 0.1, 0.5).Count == 0, "rules: screen not twice a day");
            Check(Run(t1, TimeSpan.Zero, t1.AddMinutes(-61), 0.1, 0.5).Single().Title == "Time for a break", "rules: break");
            Check(Run(t1.AddMinutes(30), TimeSpan.Zero, t1.AddMinutes(-61), 0.1, 0.5).Count == 0, "rules: break waits");
            Check(Run(t1.AddMinutes(60), TimeSpan.Zero, t1.AddMinutes(-61), 0.1, 0.5).Count == 1, "rules: break repeats");
            var c0 = t1.AddHours(2);
            Check(Run(c0, TimeSpan.Zero, null, 0.9, 0.95).Count == 0, "rules: cpu/ram need 5 min");
            Check(Run(c0.AddMinutes(5), TimeSpan.Zero, null, 0.9, 0.95).Count == 2, "rules: cpu and ram after 5 min");
            Check(Run(c0.AddMinutes(10), TimeSpan.Zero, null, 0.9, 0.95).Count == 0, "rules: then quiet");

            var procs = new ProcessSampler();
            procs.Sample(DateTime.UtcNow);
            Thread.Sleep(200);
            Check(procs.Sample(DateTime.UtcNow).Any(p => p.Name.Equals("Sundial.Agent.exe", StringComparison.OrdinalIgnoreCase) && p.Mem > 0), "process sampler");

            // The Store version: only a package that holds this very program is ours, and history from the download is brought along once.
            Check(Package.Owns(@"C:\Program Files\WindowsApps\Sundial_1.0.0.0_x64__abc", @"c:\program files\windowsapps\Sundial_1.0.0.0_x64__abc\")
                  && !Package.Owns(@"C:\Program Files\WindowsApps\Claude_1.0.0.0_x64__abc", @"C:\Sundial\") && !Package.Owns(null, @"C:\Sundial\"), "package: ours or another app's");
            Check(Package.DataDirOf("Sundial_abc").EndsWith(@"\Packages\Sundial_abc\LocalCache\Local\Sundial") && Package.DataDirOf(null).EndsWith(@"\Local\Sundial"), "package: data folder");
            string was = Path.Combine(tmp, "was"), now = Path.Combine(tmp, "now");
            Directory.CreateDirectory(Path.Combine(was, "icons"));
            Package.BringHistory(was, now);
            Check(!Directory.Exists(now), "history: nothing to bring");
            foreach (var f in new[] { "sundial.db", "sundial.db-wal", "sundial.db-shm", @"icons\a.png" }) File.WriteAllText(Path.Combine(was, f), "old");
            Package.BringHistory(was, now);
            Check(File.ReadAllText(Path.Combine(now, "sundial.db")) == "old" && File.Exists(Path.Combine(now, "sundial.db-wal")) && File.Exists(Path.Combine(now, @"icons\a.png"))
                  && Directory.GetFiles(now).Length == 2 && File.Exists(Path.Combine(was, "sundial.db")), "history: brought along whole, the old folder kept");
            // Cut short last time, with a theme already picked: starts over, and nothing of the old try stays.
            Directory.Move(now, now + ".part");
            File.WriteAllText(Path.Combine(now + ".part", "half"), "");
            Directory.CreateDirectory(now);
            File.WriteAllText(Path.Combine(now, "theme.txt"), "dark");
            Package.BringHistory(was, now);
            Check(Directory.GetFiles(now).Length == 2 && File.Exists(Path.Combine(now, "sundial.db")) && !Directory.Exists(now + ".part"), "history: brought along on the second try");
            File.WriteAllText(Path.Combine(now, "sundial.db"), "new");
            Package.BringHistory(was, now);
            Check(File.ReadAllText(Path.Combine(now, "sundial.db")) == "new", "history: never brought over newer data");
            Check(Package.Allows(new() { ["ai"] = "1" }, "ai") && !Package.Allows(new() { ["ai"] = "0" }, "ai") && Package.Allows([], "ai") != Package.IsStore, "asked first in the Store version");

            var png = Png.Encode(1, 1, [255, 0, 0, 255]);
            Check(png.AsSpan(png.Length - 4).SequenceEqual(new byte[] { 0xAE, 0x42, 0x60, 0x82 }), "png crc");

            var (name, icon) = Icons.Describe(@"C:\Windows\System32\notepad.exe", tmp);
            Check(icon != null && File.ReadAllBytes(Path.Combine(tmp, icon)).AsSpan(1, 3).SequenceEqual("PNG"u8), "notepad icon");
            Check(name.Length > 0, "notepad name");

            Console.WriteLine($"selftest ok ({name}, {icon})");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("selftest FAILED: " + e.Message);
            return 1;
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tmp, true); } catch (IOException) { }
        }
    }

    static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
    }
}
