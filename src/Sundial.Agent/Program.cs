using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using static Sundial.Agent.Native;

namespace Sundial.Agent;

// The background agent: a hidden window that receives Windows events, a tray icon, and nothing else.
// It sleeps between events; a 5-second timer only checks idle time and flushes to disk once a minute.
internal static unsafe class Program
{
    const uint WM_TRAY = WM_APP + 1;
    // Sent by the Sundial app (popup buttons). Pause messages return 1 if tracking is paused.
    const uint WM_TOGGLE_PAUSE = WM_APP + 2, WM_QUERY_PAUSE = WM_APP + 3, WM_QUIT_AGENT = WM_APP + 4, WM_RELOAD = WM_APP + 6;
    const uint WM_ADDRESS = WM_APP + 5; // the address bar reader saw a new address
    const nuint TickTimer = 1;
    const nuint CmdPause = 1, CmdFolder = 2, CmdQuit = 3, CmdOpen = 4;
    static TimeSpan _idleAfter = TimeSpan.FromMinutes(5);
    static Dictionary<string, string> _settings = new();
    static List<Rule> _rules = [];
    static readonly RuleWatch RuleWatch = new();
    static DateTime _activeSince = DateTime.UtcNow; // start of the current stretch without a break
    static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(60);

    static readonly Tracker Tracker = new();
    static readonly List<Session> Pending = new();
    // Time per website, kept beside app time: the browser's time is not split, sites are extra detail.
    static readonly Tracker SiteTracker = new();
    static readonly List<Session> PendingSites = new();
    // Time per project, from keywords: also kept beside app time.
    static readonly Tracker ProjectTracker = new();
    static readonly List<Session> PendingProjects = new();
    static List<(long Id, string[] Keywords)> _projects = [];
    static readonly Dictionary<uint, string?> ExeCache = new();
    static Store _store = null!;
    static string _dataDir = "";
    static nint _hwnd, _trayIcon, _hook;
    static uint _taskbarCreated;
    static bool _locked;
    static bool _agreed, _sites; // the Store version records nothing until the user chose what, on the dashboard's first card
    static DateTime _lastFlush;

    // Limits and alerts
    static readonly ProcessSampler Sampler = new();
    static ResourceWatch _watch = null!;
    static HashSet<string> _limited = new();
    static Dictionary<string, string> _appsByExe = new();
    static readonly SystemStats Sys = new();
    static readonly Temps Temps = new();
    static readonly TempWatch _hot = new();
    static readonly LeakWatch Leaks = new();
    static readonly Dictionary<string, DateTime> _lastShown = [];
    static string _overlayMode = "games";
    static bool _overlayAuto;
    static bool? _overlayManual;
    static Dictionary<string, string> _categoryOverrides = []; // repeat limits: when each alert was last let through
    static readonly DiskWatch DiskBusy = new();
    static Dictionary<string, int> _categoryLimits = new();
    static List<(long Id, string Kind, string Target, int Minutes)> _goals = [];
    static readonly Dictionary<string, int> LimitStage = new(StringComparer.OrdinalIgnoreCase);
    static DateTime _today;
    static TimeSpan? _dayAverage;
    static bool _dayAlerted;
    static int _ticks, _flushes;
    static nint _bigIcon;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();
        if (args is ["--describe", var exe]) // dev check: the name and icon Sundial would show for an exe
        {
            var (name, icon) = Icons.Describe(exe, Path.GetTempPath());
            Console.WriteLine($"{name} | {(icon == null ? "no icon" : Path.Combine(Path.GetTempPath(), icon))}");
            return 0;
        }
        if (args.Contains("--address")) // dev check: the site each open browser window would count as
        {
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    if (p.MainWindowHandle == 0 || ExePathOf((uint)p.Id) is not { } path || !Sites.IsBrowser(path)) continue;
                    var address = AddressBar.ReadOnce(p.MainWindowHandle, Sites.IsGecko(path));
                    Console.WriteLine($"{p.ProcessName}: {address} → {(Sites.IsPrivate(p.MainWindowTitle, Sites.IsGecko(path)) ? "private" : Sites.FromAddress(address, p.MainWindowTitle) ?? "no site")}");
                }
            return 0;
        }
        if (args.Contains("--temps")) // dev check: every temperature Sundial can read
        {
            using var t = new Temps(watchCpu: false);
            CoInitializeEx(0, 0);
            var cpu = Temps.CpuFromLibreHardwareMonitor();
            if (cpu.Count == 0) cpu = Temps.CpuFromWebServer();
            if (cpu.Count == 0) Console.WriteLine("cpu: LibreHardwareMonitor not found (no WMI sensors, no web server on 127.0.0.1:8085)");
            foreach (var (kind, sensor, c) in cpu.Concat(t.Read())) Console.WriteLine($"{kind} {sensor}: {c:0.0} C");
            return 0;
        }
        if (args.Contains("--open")) // dev check: the apps that count as open right now
        {
            using (var st = new Store(Path.Combine(Package.DataDir, "sundial.db"), p => (p, null)))
                _appsByExe = st.AppsByExe();
            foreach (var path in OpenApps(Sampler.Sample(DateTime.UtcNow).Select(p => p.Name)).Select(Store.Key).Distinct(StringComparer.OrdinalIgnoreCase))
                Console.WriteLine(path);
            return 0;
        }
        if (args is ["--bench", var bPid, var bSeconds, var bFile, .. var bName] && int.TryParse(bPid, out var benchPid) && int.TryParse(bSeconds, out var benchSeconds))
            return Bench.Run(benchPid, Math.Clamp(benchSeconds, 5, 3600), bFile, bName is [var n] ? n : null); // the Test tab
        if (args is ["--net", var pipe]) return NetMeter.Run(pipe); // the Network page
        if (args.Contains("--describe")) { Console.WriteLine("usage: --describe <exe>"); return 2; } // never start tracking by mistake

        bool notifyTest = args.Contains("--test-notify"); // dev check: shows one notification and exits
        using var single = new Mutex(true, @"Local\Sundial.Agent", out bool first);
        if (!first && !notifyTest) return 0;

        _dataDir = Package.DataDir;
        if (Package.IsStore)
            try { Package.BringHistory(Package.DataDirOf(null), _dataDir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Starting empty would give the history up for good; the next start tries again.
                Directory.CreateDirectory(_dataDir);
                Log(e);
                Toast.Show("Sundial couldn't copy your history", "It is safe in the old folder. Check that the drive has space, then open Sundial again.");
                return 1;
            }
        var iconDir = Path.Combine(_dataDir, "icons");
        Directory.CreateDirectory(iconDir);
        bool fresh = !File.Exists(Path.Combine(_dataDir, "sundial.db"));
        _store = new Store(Path.Combine(_dataDir, "sundial.db"), p => Icons.Describe(p, iconDir));
        if (fresh) _store.SaveSetting("welcome", "1"); // the dashboard greets a new user until they close the card
        _watch = new ResourceWatch(_store.LoadBaselines());
        foreach (var (kind, title, at) in _store.AlertsSince(DateTime.UtcNow.AddDays(-1))) _lastShown[RepeatKey(kind, title)] = at; // a day: the longest repeat limit
        _limited = _store.LimitedPaths();
        _categoryLimits = _store.CategoryLimits();
        _goals = _store.Goals();
        _projects = _store.Projects();
        ApplySettings();

        CreateHiddenWindow();
        RegisterHotKey(_hwnd, 1, 0x4003, 'O'); // MOD_ALT | MOD_CONTROL | MOD_NOREPEAT; fails harmlessly if another app has it
        AddTrayIcon();
        AddressBar.Start(_hwnd, WM_ADDRESS);
        if (notifyTest)
        {
            var test = new Alert("test", "Sundial notifications work", "This is a test from Sundial.");
            bool quiet = args.Contains("--quiet"); // the Silent style: notification center only, no sound
            if (Toast.Show(test.Title, test.Detail, quiet, sound: !quiet)) return 0;
            bool shown = Notify(test, save: false); // 2: only the tray balloon fallback worked
            Thread.Sleep(6000);
            RemoveTrayIcon();
            return shown ? 2 : 1;
        }
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, &OnForeground, 0, 0, WINEVENT_OUTOFCONTEXT);
        WTSRegisterSessionNotification(_hwnd, 0);
        SetTimer(_hwnd, TickTimer, 5000, 0);

        _lastFlush = DateTime.UtcNow;
        Tracker.Focus(AppOf(GetForegroundWindow()), _lastFlush);
        FocusSite(GetForegroundWindow(), _lastFlush);
        if (fresh) OpenUi("dashboard"); // a first start with nothing to see looks like nothing happened

        MSG msg;
        while (GetMessageW(&msg, 0, 0, 0) > 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        Flush();
        _store.SaveBaselines(_watch.Baselines);
        UnhookWinEvent(_hook);
        RemoveTrayIcon();
        _store.Dispose();
        return 0;
    }

    static void CreateHiddenWindow()
    {
        var cls = Marshal.StringToHGlobalUni("Sundial.Agent.Window"); // lives for the whole process
        var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = GetModuleHandleW(0), lpszClassName = cls };
        RegisterClassExW(&wc);
        // A real top-level window (never shown), because message-only windows miss power and taskbar broadcasts.
        _hwnd = CreateWindowExW(0, cls, cls, WS_POPUP, 0, 0, 0, 0, 0, 0, wc.hInstance, 0);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            var now = DateTime.UtcNow;
            switch (msg)
            {
                case WM_TIMER:
                    OnTick(now);
                    return 0;
                case WM_TRAY:
                    var ev = (uint)(lParam & 0xFFFF);
                    if (ev == WM_LBUTTONUP) OpenUi("dashboard");
                    // Left-click opens the app, right-click the popup; Shift+right-click keeps the plain menu as a fallback.
                    if (ev == WM_RBUTTONUP)
                        if (GetKeyState(VK_SHIFT) < 0) ShowMenu(); else OpenUi("popup");
                    if (ev == NIN_BALLOONUSERCLICK) OpenUi("dashboard");
                    return 0;
                case WM_WTSSESSION_CHANGE:
                    if (wParam == WTS_SESSION_LOCK) { _locked = true; Tracker.GoAway(now, now); SiteTracker.GoAway(now, now); ProjectTracker.GoAway(now, now); }
                    if (wParam == WTS_SESSION_UNLOCK) { _locked = false; Back(now); }
                    if (wParam == WTS_REMOTE_CONNECT && _agreed) Notify(WatchRule.RemoteConnected(DateTime.Now));
                    return 0;
                case WM_POWERBROADCAST:
                    if (wParam == PBT_APMSUSPEND) { Tracker.GoAway(now, now); SiteTracker.GoAway(now, now); ProjectTracker.GoAway(now, now); Flush(); }
                    if (wParam == PBT_APMRESUMEAUTOMATIC && !_locked) Back(now);
                    return 1;
                case WM_QUERYENDSESSION:
                    Flush();
                    return 1;
                case WM_TOGGLE_PAUSE:
                    if (!_agreed) OpenUi("dashboard"); // the choice is there
                    else Pause(!Tracker.Paused);
                    UpdateTip();
                    return Tracker.Paused ? 1 : 0;
                case WM_QUERY_PAUSE:
                    return Tracker.Paused ? 1 : 0;
                case WM_ADDRESS:
                    if (!Tracker.Away && !_locked && Sites.IsBrowser(Tracker.CurrentApp) && (FocusSite(GetForegroundWindow(), now) | FocusProject(GetForegroundWindow(), now))) Save();
                    return 0;
                case 0x0312: // WM_HOTKEY: Ctrl+Alt+O
                    _overlayManual = !Overlay.Visible;
                    UpdateOverlay();
                    return 0;
                case WM_RELOAD: // the dashboard saved a setting that should apply now, not at the next minute's reload
                    ApplySettings();
                    return 0;
                case WM_QUIT_AGENT:
                    DestroyWindow(_hwnd);
                    return 0;
                case WM_DESTROY:
                    PostQuitMessage(0);
                    return 0;
            }
            if (msg == _taskbarCreated && msg != 0) { AddTrayIcon(); return 0; } // Explorer restarted
        }
        catch (Exception e) { Log(e); } // exceptions must not cross back into Win32
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    [UnmanagedCallersOnly]
    static void OnForeground(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (_locked) return;
            var before = Tracker.CurrentApp;
            var now = DateTime.UtcNow;
            Tracker.Focus(AppOf(hwnd), now);
            if (_overlayMode == "games" || _overlayManual != null) UpdateOverlay();
            bool siteChanged = FocusSite(hwnd, now) | FocusProject(hwnd, now);
            // Save on every switch, so a newly opened app shows in the dashboard right away, not up to a minute later.
            if (!string.Equals(before, Tracker.CurrentApp, StringComparison.OrdinalIgnoreCase) || siteChanged) Save();
        }
        catch (Exception e) { Log(e); }
    }

    static void OnTick(DateTime now)
    {
        if (!_agreed)
        {
            if (now - _lastFlush >= FlushEvery) Flush(); // reads the settings again
            return;
        }
        // shortcut: watching a video without touching input counts as away after the idle timeout; upgrade by checking fullscreen/audio.
        var idle = IdleTime();
        if (!Tracker.Away && idle >= _idleAfter) { Tracker.GoAway(now - idle, now); SiteTracker.GoAway(now - idle, now); ProjectTracker.GoAway(now - idle, now); }
        else if (Tracker.Away && !_locked && idle < TimeSpan.FromSeconds(10)) Back(now);

        // A Store app that was still loading when it got focus has no app yet; its window doesn't change, so look again.
        if (Tracker.CurrentApp == null && !Tracker.Away && !_locked && AppOf(GetForegroundWindow()) is { } late)
        {
            Tracker.Focus(late, now);
            Save();
        }
        // Switching tabs changes the title, not the window: look at the browser's title again.
        if (!Tracker.Away && !_locked && Sites.IsBrowser(Tracker.CurrentApp) && FocusSite(GetForegroundWindow(), now)) Save();
        // Titles change inside an app too (another file, another tab), so look at the project again.
        if (!Tracker.Away && !_locked && FocusProject(GetForegroundWindow(), now)) Save();

        if (now - _lastFlush >= FlushEvery) Flush();

        NewDay();
        CheckLimit(now);
        CheckFocus();
        if (++_ticks % 6 == 0) // every 30 s
        {
            var programs = Sampler.Sample(now);
            var (used, total) = Memory();
            var gpuByPid = new Dictionary<int, double>();
            var gpu = Sys.Gpu(gpuByPid);
            var gpuByName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (pid, share) in gpuByPid)
                if (Sampler.Names.TryGetValue(pid, out var pname)) gpuByName[pname] = gpuByName.GetValueOrDefault(pname) + share;
            var temps = Temps.Read();
            try { _store.SaveSystem(now, Sys.Cpu(), (double)used / total, gpu); _store.SaveProgramHour(now, programs, gpuByName); _store.SaveTemps(now, temps); SaveBattery(now); }
            catch (SqliteException e) { Log(e); }
            foreach (var a in _hot.Sample(temps, now)) Notify(a);
            foreach (var a in _watch.Sample(programs, now, Path.GetFileName(Tracker.CurrentApp), ((double)used / total, total / (double)(1L << 30))))
                Notify(a);
            foreach (var a in DiskBusy.Sample(Sampler.IoRate, now, Path.GetFileName(Tracker.CurrentApp))) Once("diskio:" + a.Title, a);
            if (_rules.Count > 0) CheckRules(now, programs);
            CheckCategoryLimits();
            CheckGoals();
            CheckWatch(programs);
            if (!Tracker.Paused && !_locked)
                try { _store.SaveOpen(OpenApps(programs.Select(p => p.Name)), now, TimeSpan.FromSeconds(75)); }
                catch (SqliteException e) { Log(e); }
            // Left alone, .NET lets about 15 MB of garbage pile up before it cleans. Once a minute costs about a millisecond.
            if (_ticks % 12 == 0) GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
    }

    // Camera and microphone every 30 s, startup programs every minute, disk space every 10 minutes.
    static void CheckWatch(List<(string Name, double Cpu, long Mem)> programs)
    {
        try
        {
            foreach (var (device, app) in Watch.DevicesInUse(programs.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)))
                Once($"{device}:{app}", WatchRule.Device(device, app));
            if (_ticks % 120 == 0)
            {
                var counts = Sampler.Names.Values.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                foreach (var a in Leaks.Sample(programs.Select(p => (p.Name, p.Mem, counts.GetValueOrDefault(p.Name, 1)))))
                    Once("leak:" + a.Title, a);
            }
            if (_ticks % 120 == 0) CheckRestart();
            if (_ticks % 120 == 0)
                foreach (var (drive, free, total) in Watch.Drives())
                    if (WatchRule.DiskLow(free, total)) Once("disk:" + drive, WatchRule.Disk(drive, free, total));
            if (_ticks % 12 == 0) { CheckStartup(); CheckRemote(); }
            if (_ticks % 120 == 0)
                foreach (var (provider, health) in Watch.Protection())
                    if (WatchRule.Protection(provider, health) is { } a) Once("protection:" + provider, a);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log(e); }
    }

    // Once a day per key: the day's stages are kept, so a restart doesn't repeat it.
    static void Once(string key, Alert a)
    {
        if (LimitStage.GetValueOrDefault(key) > 0) return;
        LimitStage[key] = 1;
        SaveStages();
        Notify(a);
    }

    // Startup entries are remembered across restarts, so one added while Sundial was off is still caught. The first look only learns.
    static void CheckStartup()
    {
        var now = Watch.StartupEntries();
        var saved = _settings.GetValueOrDefault("startup_known");
        if (saved != null)
            foreach (var key in WatchRule.NewStartup(saved.Split('\n'), now.Keys)) Notify(WatchRule.Startup(key, now[key]));
        var text = string.Join('\n', now.Keys.Order(StringComparer.OrdinalIgnoreCase));
        if (text == saved) return;
        _settings["startup_known"] = text;
        try { _store.SaveSetting("startup_known", text); }
        catch (SqliteException e) { Log(e); }
    }

    // When Windows Update first asked for a restart is remembered, so a restart of Sundial doesn't reset the wait.
    static void CheckRestart()
    {
        if (RestartRule.Uptime(Environment.TickCount64 / 86_400_000.0) is { } up) Once("restart:uptime", up);
        bool pending = Watch.UpdateRestartPending();
        var saved = _settings.GetValueOrDefault("restart_pending_since") ?? "";
        DateTime? since = DateTime.TryParse(saved, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : null;
        var keep = !pending ? "" : since?.ToString("o") ?? DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        if (keep != saved)
        {
            _settings["restart_pending_since"] = keep;
            try { _store.SaveSetting("restart_pending_since", keep); }
            catch (SqliteException e) { Log(e); }
        }
        if (pending && RestartRule.Update(since, DateTime.Now) is { } a) Once("restart:update", a);
    }

    static void CheckRemote()
    {
        bool on = Watch.RemoteDesktopOn();
        var last = _settings.GetValueOrDefault("remote_desktop");
        if (WatchRule.RemoteTurnedOn(last, on)) Notify(WatchRule.RemoteOn());
        var now = on ? "1" : "0";
        if (now == last) return;
        _settings["remote_desktop"] = now;
        try { _store.SaveSetting("remote_desktop", now); }
        catch (SqliteException e) { Log(e); }
    }

    static void CheckRules(DateTime now, List<(string Name, double Cpu, long Mem)> programs)
    {
        var today = _rules.Any(r => r.Kind == "screen") ? _store.TrackedToday() : TimeSpan.Zero;
        bool active = !Tracker.Away && !Tracker.Paused && !_locked;
        var (used, total) = Memory();
        var topCpu = programs.Count > 0 ? programs.MaxBy(p => p.Cpu).Name : null;
        var topMem = programs.Count > 0 ? programs.MaxBy(p => p.Mem).Name : null;
        foreach (var a in RuleWatch.Check(_rules, now, DateTime.Today, today, active ? _activeSince : null,
                     Math.Min(1, programs.Sum(p => p.Cpu)), topCpu, used / (double)total, used / (double)(1L << 30), total / (double)(1L << 30), topMem))
            Notify(a);
    }

    static void NewDay()
    {
        if (_today == DateTime.Today) return;
        _today = DateTime.Today;
        LimitStage.Clear();
        foreach (var kv in LimitRule.LoadStages(_store.LoadSettings().GetValueOrDefault("limit_stages"), _today)) LimitStage[kv.Key] = kv.Value;
        BlockNoticeAt.Clear();
        _dayAlerted = false;
        _dayAverage = _store.DailyAverage();
        SendReview();
        Prune();
    }

    static void Prune()
    {
        int days = int.TryParse(_settings.GetValueOrDefault("history_days"), out var d) ? d : 90;
        try { _store.PruneSystem(DateTime.UtcNow, days); } catch (SqliteException e) { Log(e); }
    }

    // Once, on the first day of each week (Windows' region setting), the week in review.
    static void SendReview()
    {
        var today = DateTime.Today;
        var first = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\International", "iFirstDayOfWeek", "0") as string;
        var firstDay = int.TryParse(first, out var i) && i is >= 0 and <= 6 ? (DayOfWeek)((i + 1) % 7) : DayOfWeek.Monday;
        if (today.DayOfWeek != firstDay || _settings.GetValueOrDefault("review_sent") == today.ToString("yyyy-MM-dd")) return;
        try
        {
            var last = _store.TrackedBetween(today.AddDays(-7).ToUniversalTime(), today.ToUniversalTime());
            var before = _store.TrackedBetween(today.AddDays(-14).ToUniversalTime(), today.AddDays(-7).ToUniversalTime());
            _store.SaveSetting("review_sent", today.ToString("yyyy-MM-dd"));
            _settings["review_sent"] = today.ToString("yyyy-MM-dd");
            if (ReviewRule.Message(last, before) is { } a) Notify(a);
        }
        catch (SqliteException e) { Log(e); }
    }

    static void CheckLimit(DateTime now)
    {
        var app = Tracker.CurrentApp;
        if (app == null || _locked || !_limited.Contains(Store.Key(app))) return;
        if (_store.LimitStatus(app) is not { } st) return;

        var used = st.Used + Tracker.UnsavedFor(app, now);
        foreach (var s in Pending) if (string.Equals(s.App, app, StringComparison.OrdinalIgnoreCase)) used += s.End - s.Start;

        if (st.Limit is { } limit && LimitRule.Stage(used, limit) is var stage && stage > LimitStage.GetValueOrDefault(app))
        {
            LimitStage[app] = stage;
            SaveStages();
            if (stage < 2 || !st.Block) Notify(LimitRule.Message(stage, st.Name, used, limit)); // when blocking, the block notice says it
        }
        // Minimize, never close: closing could lose unsaved work. Each time it comes back, it goes down again.
        // Read every tick, so "15 more minutes" on the Blocks page takes effect at once.
        bool open = DateTime.UtcNow < st.UnblockedUntil;
        bool usedUp = LimitRule.ShouldBlock(used, st.Limit ?? TimeSpan.MaxValue, st.Block && !open, app);
        var hoursEnd = !usedUp && st.Hours is { } h ? LimitPlan.BlockedUntil(DateTime.Now, h.From, h.To, h.Days) : null;
        bool offHours = hoursEnd != null && LimitRule.ShouldBlock(TimeSpan.Zero, TimeSpan.Zero, !open, app);
        var (warn, block) = Grace.Step(app, usedUp || offHours, now);
        if (warn) Notify(LimitRule.BlockSoon(st.Name, BlockGrace.Length, hoursEnd), toast: !ShowWarning(st.Id, DateTime.UtcNow + BlockGrace.Length));
        if (block && GetForegroundWindow() is var hwnd && AppOf(hwnd) == app)
        {
            ShowWindow(hwnd, 6); // SW_MINIMIZE
            bool first = !BlockNoticeAt.ContainsKey(app);
            if (first || now - BlockNoticeAt[app] >= TimeSpan.FromMinutes(1))
            {
                BlockNoticeAt[app] = now;
                Notify(hoursEnd is { } until ? LimitRule.BlockedHours(st.Name, until) : LimitRule.Blocked(st.Name, st.Limit!.Value), save: first); // the first goes in the alert history, the rest only show
            }
        }
    }

    static (int Percent, bool Plugged)? _battery;

    // Laptops: the charge, saved only when it changes, so it is a row per percent.
    static void SaveBattery(DateTime now)
    {
        if (Battery.Read() is not { } b || _battery == (b.Percent, b.Plugged)) return;
        _store.SaveBattery(now, b);
        _battery = (b.Percent, b.Plugged);
    }

    static void SaveStages()
    {
        try { _store.SaveSetting("limit_stages", LimitRule.SaveStages(_today, LimitStage)); }
        catch (SqliteException e) { Log(e); }
    }

    static readonly BlockGrace Grace = new();
    static DateTime? _focusEnd; // while a focus session runs, for the tray tip
    static DateTime _focusNoticeAt;

    // A focus session blocks its apps at once (they were chosen for it), and says how it went when it ends.
    static void CheckFocus()
    {
        var now = DateTime.UtcNow;
        try
        {
            var f = _store.ActiveFocus(Tracker.CurrentApp);
            if (f is not { } s)
            {
                if (_focusEnd != null) { _focusEnd = null; UpdateTip(); } // ended early on the Focus page
                return;
            }
            if (now >= s.PlanEnd)
            {
                _store.EndFocus(s.Id, s.PlanEnd);
                _focusEnd = null;
                UpdateTip();
                Notify(FocusRule.Done(s.PlanEnd - s.Start, s.Blocked));
                return;
            }
            _focusEnd = s.PlanEnd;
            UpdateTip();
            if (s.BlocksName is { } name && !_locked && Tracker.CurrentApp is { } app
                && LimitRule.ShouldBlock(TimeSpan.Zero, TimeSpan.Zero, true, app) // never Windows' own programs
                && GetForegroundWindow() is var hwnd && AppOf(hwnd) == app)
            {
                ShowWindow(hwnd, 6); // SW_MINIMIZE
                _store.FocusBlocked(s.Id);
                if (now - _focusNoticeAt >= TimeSpan.FromMinutes(1))
                {
                    _focusNoticeAt = now;
                    Notify(FocusRule.Blocked(name, s.PlanEnd - now), save: false);
                }
            }
        }
        catch (SqliteException e) { Log(e); }
    }
    static readonly Dictionary<string, DateTime> BlockNoticeAt = new(StringComparer.OrdinalIgnoreCase);

    // Like app limits, for a whole category: warn 5 minutes before, at the limit, then every 30 minutes over.
    static void CheckCategoryLimits()
    {
        if (_categoryLimits.Count == 0 || _locked) return;
        Save(); // count the time up to now
        var today = _store.TodayByCategory();
        foreach (var (category, minutes) in _categoryLimits)
        {
            var used = TimeSpan.FromMinutes(today.GetValueOrDefault(category));
            var key = "category:" + category;
            int stage = LimitRule.Stage(used, TimeSpan.FromMinutes(minutes));
            if (stage <= LimitStage.GetValueOrDefault(key)) continue;
            LimitStage[key] = stage;
            SaveStages();
            Notify(LimitRule.Message(stage, category, used, TimeSpan.FromMinutes(minutes)));
        }
    }

    // Once a day per goal, when it's reached (kept with the limit stages, so a restart doesn't repeat it).
    static void CheckGoals()
    {
        if (_goals.Count == 0 || _locked) return;
        try
        {
            Dictionary<string, double>? byCategory = null;
            double? focus = null;
            foreach (var (id, kind, target, minutes) in _goals)
            {
                var key = "goal:" + id;
                if (LimitStage.GetValueOrDefault(key) > 0) continue;
                double done = kind == "focus" ? focus ??= _store.FocusMinutesToday()
                    : (byCategory ??= _store.TodayByCategory()).GetValueOrDefault(target);
                if (!GoalRule.Reached(done, minutes)) continue;
                LimitStage[key] = 1;
                SaveStages();
                Notify(GoalRule.Message(kind, target, minutes));
            }
        }
        catch (SqliteException e) { Log(e); }
    }

    // What counts as the same alert for a repeat limit: numbers aside, so "3 days" and "4 days" match.
    static string RepeatKey(string kind, string title) => kind + ":" + string.Concat(title.Where(c => !char.IsDigit(c)));

    static bool Notify(Alert a, bool save = true, bool toast = true)
    {
        if (save && _settings.GetValueOrDefault("alert." + a.Kind) == "0") return false; // turned off in Settings
        if (save && AlertConfig.Repeat(_settings, a.Kind) is > 0 and var every)
        {
            // The same thing again within the user's repeat limit: skip it entirely.
            var key = RepeatKey(a.Kind, a.Title);
            if (_lastShown.TryGetValue(key, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(every)) return false;
            _lastShown[key] = DateTime.UtcNow;
        }
        if (save)
            try { _store.AddAlert(a.Kind, a.Title, a.Detail); }
            catch (SqliteException e) { Log(e); }
        var style = AlertConfig.Style(_settings, a.Kind);
        if (!toast || style == "app") return true; // "Sundial only": just the history
        bool sound = _settings.GetValueOrDefault("alert.sound") != "0";

        if (_bigIcon == 0)
        {
            nint icon; uint id;
            if (PrivateExtractIconsW(Environment.ProcessPath!, 0, 48, 48, &icon, &id, 1, 0) == 1) _bigIcon = icon;
        }
        if (Toast.Show(a.Title, a.Detail, quiet: style == "silent", sound)) return true;
        if (style == "silent") return false; // a balloon can only pop up
        // Fallback: a tray balloon. It shows, but isn't kept in the notification center and is dropped during Do not disturb.
        var d = TrayData(NIF_INFO);
        d.dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON | NIIF_RESPECT_QUIET_TIME | (sound ? 0 : NIIF_NOSOUND);
        d.hBalloonIcon = _bigIcon;
        Copy(a.Title, d.szInfoTitle, 64); // d is a local, so its buffers are already fixed
        Copy(a.Detail, d.szInfo, 256);
        return Shell_NotifyIconW(NIM_MODIFY, &d) != 0;
    }

    static void Copy(string text, char* dest, int size)
    {
        var n = Math.Min(text.Length, size - 1);
        text.AsSpan(0, n).CopyTo(new Span<char>(dest, size));
        dest[n] = '\0';
    }

    static void Back(DateTime now)
    {
        if (Tracker.Away) _activeSince = now; // back from a break: a new stretch starts
        Tracker.ComeBack(now);
        SiteTracker.ComeBack(now); ProjectTracker.ComeBack(now);
        Tracker.Focus(AppOf(GetForegroundWindow()), now);
        FocusSite(GetForegroundWindow(), now);
        FocusProject(GetForegroundWindow(), now);
    }

    // The site in the browser in front, from its address bar (its title where there is none); true if it changed.
    static bool FocusSite(nint hwnd, DateTime now)
    {
        if (hwnd == 0 || ProcessIdOf(hwnd) == (uint)Environment.ProcessId) return false; // our own menu: not a switch
        var before = SiteTracker.CurrentApp;
        string? site = null;
        if (_sites && Sites.IsBrowser(Tracker.CurrentApp))
        {
            bool gecko = Sites.IsGecko(Tracker.CurrentApp);
            AddressBar.Watch(hwnd, gecko);
            var title = WindowTitle(hwnd);
            site = Sites.IsPrivate(title, gecko) ? null : AddressBar.Get(hwnd) switch
            {
                null or AddressBar.Private => null, // null: not read yet, and a moment of no site beats a moment of the wrong one
                AddressBar.NoBar => Sites.FromTitle(title) is { } named && Sites.CategoryOf(named) != null ? named : null, // any other name could be a piece of the page's title
                var address => Sites.FromAddress(address, title),
            };
        }
        else AddressBar.Watch(0, false);
        SiteTracker.Focus(site, now);
        return before != SiteTracker.CurrentApp;
    }

    // The project of the window in front, from its title, app and site (set by FocusSite first); true if it changed.
    static bool FocusProject(nint hwnd, DateTime now)
    {
        if (hwnd == 0 || ProcessIdOf(hwnd) == (uint)Environment.ProcessId) return false; // our own menu: not a switch
        var before = ProjectTracker.CurrentApp;
        string? project = null;
        if (_projects.Count > 0 && Tracker.CurrentApp is { } app && !app.EndsWith(@"\Sundial.exe", StringComparison.OrdinalIgnoreCase)
            && (!Sites.IsBrowser(app) || _sites && AddressBar.Get(hwnd) is not (null or AddressBar.Private))
            && WindowTitle(hwnd) is var title && !Sites.IsPrivate(title, Sites.IsGecko(app)))
            project = ProjectRule.Match(_projects, title, Path.GetFileNameWithoutExtension(app), SiteTracker.CurrentApp)?.ToString();
        ProjectTracker.Focus(project, now);
        return before != ProjectTracker.CurrentApp;
    }

    // Writes tracked time up to now, including the app still in front.
    static void Save()
    {
        var now = DateTime.UtcNow;
        Pending.AddRange(Tracker.Drain(now));
        PendingSites.AddRange(SiteTracker.Drain(now));
        PendingProjects.AddRange(ProjectTracker.Drain(now));
        try
        {
            _store.Save(Pending);
            Pending.Clear(); // only dropped once safely written
            _store.SaveSites(PendingSites);
            PendingSites.Clear();
            _store.SaveProjects(PendingProjects);
            PendingProjects.Clear();
        }
        catch (SqliteException e) { Log(e); }
    }

    static void Flush()
    {
        var now = DateTime.UtcNow;
        Save();
        ExeCache.Clear(); // process ids get reused, so don't trust old entries for long
        _lastFlush = now;
        UpdateTip();

        try
        {
            _limited = _store.LimitedPaths(); // picks up limits set in the dashboard within a minute
            _categoryLimits = _store.CategoryLimits();
            _goals = _store.Goals();
            _projects = _store.Projects();
            _appsByExe = _store.AppsByExe();
            _trayExes = TrayExes();
            ApplySettings();
            if (++_flushes % 10 == 0) _store.SaveBaselines(_watch.Baselines);
            if (!_dayAlerted && DayRule.IsHigh(_store.TrackedToday(), _dayAverage, _watch.Limits))
            {
                _dayAlerted = true;
                Notify(new("day", "Screen time is high today",
                    $"{LimitRule.Fmt(_store.TrackedToday())} so far. Your usual day is {LimitRule.Fmt(_dayAverage!.Value)}."));
            }
        }
        catch (SqliteException e) { Log(e); }
    }

    static void ApplySettings()
    {
        var keep = _settings.GetValueOrDefault("history_days");
        _settings = _store.LoadSettings();
        if (keep != null && keep != _settings.GetValueOrDefault("history_days")) Prune(); // shortened in Settings: apply now
        bool agreed = !Package.IsStore || _settings.ContainsKey("websites");
        if (agreed != _agreed || !agreed) Pause(!agreed);
        _agreed = agreed;
        _sites = Package.Allows(_settings, "websites");
        if (int.TryParse(_settings.GetValueOrDefault("idle_minutes"), out var m) && m is >= 1 and <= 60)
            _idleAfter = TimeSpan.FromMinutes(m);
        _watch.Limits = Thresholds.Current = Thresholds.From(_settings);
        _rules = _store.LoadRules();
        _overlayMode = _settings.GetValueOrDefault("overlay") is { } mode && mode is "on" or "off" ? mode : "games";
        Overlay.Corner = _settings.GetValueOrDefault("overlay.corner") ?? "topright";
        if (_overlayMode == "games") _categoryOverrides = _store.CategoryOverrides();
        UpdateOverlay();
    }

    static void Pause(bool paused)
    {
        var now = DateTime.UtcNow;
        Tracker.SetPaused(paused, now); SiteTracker.SetPaused(paused, now); ProjectTracker.SetPaused(paused, now);
    }

    // The stats overlay: always, or only while an app in the Games category is in front (the default).
    // Ctrl+Alt+O shows or hides it by hand; that holds until the automatic answer changes (a game opens or closes).
    static void UpdateOverlay()
    {
        bool auto = _overlayMode == "on" || _overlayMode == "games" && !_locked && IsGame(Tracker.CurrentApp);
        if (auto != _overlayAuto) (_overlayAuto, _overlayManual) = (auto, null);
        Overlay.Show(_overlayManual ?? auto, Temps);
    }

    static bool IsGame(string? path) =>
        path != null && CategoryRules.ForApp(path, Path.GetFileNameWithoutExtension(path), _categoryOverrides) == "Games";

    // Every app with a window open, in front or not, plus apps seen before that run with no window (in the tray).
    static IEnumerable<string> OpenApps(IEnumerable<string> processes)
    {
        uint self = (uint)Environment.ProcessId;
        foreach (var hwnd in OpenWindows.List())
            if (ProcessIdOf(hwnd) != self && AppOf(hwnd) is { } path) yield return path;
        foreach (var name in processes)
            if (_appsByExe.TryGetValue(name, out var path)) yield return path;
        // Tray apps, even ones never opened: running in this session and listed by Windows as having a tray icon.
        ProcessIdToSessionId(self, out var session);
        foreach (var (pid, name) in Sampler.Names)
            if (_trayExes.Contains(Path.GetFileName(name)) && ProcessIdToSessionId((uint)pid, out var s) != 0 && s == session
                && ExePath((uint)pid) is { } path && _trayExes.Contains(Store.Key(path)))
                yield return path;
    }

    static HashSet<string> _trayExes = TrayExes();

    // Every program that has ever put an icon in the tray (Windows 11 keeps them per user): each one's file name,
    // for a cheap first check, and its full path with versions wildcarded the way the apps table keys them.
    public static HashSet<string> TrayExes()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        foreach (var sub in key?.GetSubKeyNames() ?? [])
        {
            using var k = key!.OpenSubKey(sub);
            if (k?.GetValue("ExecutablePath") is not string p || TrayPath(p) is not { } full) continue;
            var exe = Path.GetFileName(full);
            if (exe is "" or "explorer.exe" or "Sundial.Agent.exe" or "Sundial.exe") continue; // the shell always runs; we don't count ourselves
            set.Add(exe);
            set.Add(Store.Key(full));
        }
        return set;
    }

    // Paths there may start with a known-folder id instead of the folder.
    public static string? TrayPath(string p)
    {
        if (!p.StartsWith('{')) return p;
        int end = p.IndexOf('}');
        if (end < 0) return null;
        var folder = p[1..end].ToUpperInvariant() switch
        {
            "6D809377-6AF0-444B-8957-A3773F02200E" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "1AC14E77-02E7-4E5D-B744-2EB1AE5198B7" => Environment.GetFolderPath(Environment.SpecialFolder.System),
            "F38BF404-1D43-42F2-9305-67DE0B28FC23" => Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            _ => null,
        };
        return folder == null ? null : folder + p[(end + 1)..];
    }

    static string? AppOf(nint hwnd)
    {
        if (hwnd == 0) return null;
        uint pid = ProcessIdOf(hwnd);
        if (pid == (uint)Environment.ProcessId) return Tracker.CurrentApp; // our own menu took focus: not a switch
        var path = ExePath(pid);

        // Store apps are hosted by ApplicationFrameHost; the real app owns a child window.
        if (path != null && path.EndsWith(@"\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            _childPid = 0;
            _hostPid = pid;
            EnumChildWindows(hwnd, &FindChildApp, 0);
            // Still starting up, no app inside yet: count nothing; OnTick asks again until the app shows up.
            path = _childPid != 0 ? ExePath(_childPid) : null;
        }
        return path;
    }

    static uint _hostPid, _childPid;

    [UnmanagedCallersOnly]
    static int FindChildApp(nint child, nint _)
    {
        uint pid = ProcessIdOf(child);
        if (pid == _hostPid) return 1;
        _childPid = pid;
        return 0;
    }

    static string? ExePath(uint pid)
    {
        if (!ExeCache.TryGetValue(pid, out var path)) ExeCache[pid] = path = ExePathOf(pid);
        return path;
    }

    // ---- Tray ----

    static void AddTrayIcon()
    {
        if (_trayIcon == 0)
        {
            int size = GetSystemMetrics(SM_CXSMICON);
            nint icon; uint id;
            if (PrivateExtractIconsW(Environment.ProcessPath!, 0, size, size, &icon, &id, 1, 0) == 1) _trayIcon = icon;
        }
        var d = TrayData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        d.uCallbackMessage = WM_TRAY;
        d.hIcon = _trayIcon;
        SetTip(ref d, TipText());
        Shell_NotifyIconW(NIM_ADD, &d);
    }

    static void UpdateTip()
    {
        var d = TrayData(NIF_TIP);
        SetTip(ref d, TipText());
        Shell_NotifyIconW(NIM_MODIFY, &d);
    }

    static void RemoveTrayIcon()
    {
        var d = TrayData(0);
        Shell_NotifyIconW(NIM_DELETE, &d);
        if (_trayIcon != 0) DestroyIcon(_trayIcon);
    }

    static NOTIFYICONDATAW TrayData(uint flags) =>
        new() { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = _hwnd, uID = 1, uFlags = flags };

    static void SetTip(ref NOTIFYICONDATAW d, string text)
    {
        fixed (char* tip = d.szTip)
        {
            var n = Math.Min(text.Length, 127);
            text.AsSpan(0, n).CopyTo(new Span<char>(tip, 128));
            tip[n] = '\0';
        }
    }

    static string TipText() => Tracker.Paused ? "Sundial · paused"
        : _focusEnd is { } end ? $"Sundial · focusing, {Format(end - DateTime.UtcNow)} left"
        : $"Sundial · {Format(_store.TrackedToday())} today";

    static void ShowMenu()
    {
        Flush(); // so "Today" includes the last minute
        var menu = CreatePopupMenu();
        AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, $"Today: {Format(_store.TrackedToday())}");
        AppendMenuW(menu, MF_SEPARATOR, 0, null);
        AppendMenuW(menu, MF_STRING, CmdOpen, "Open Sundial");
        AppendMenuW(menu, MF_STRING, CmdPause, Tracker.Paused ? "Resume tracking" : "Pause tracking");
        AppendMenuW(menu, MF_STRING, CmdFolder, "Open data folder");
        AppendMenuW(menu, MF_SEPARATOR, 0, null);
        AppendMenuW(menu, MF_STRING, CmdQuit, "Quit Sundial");

        POINT p;
        GetCursorPos(&p);
        SetForegroundWindow(_hwnd); // required, or the menu won't close when clicking elsewhere
        var cmd = (nuint)TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, p.X, p.Y, 0, _hwnd, 0);
        DestroyMenu(menu);

        if (cmd == CmdOpen) OpenUi("dashboard");
        else if (cmd == CmdPause) PostMessageW(_hwnd, WM_TOGGLE_PAUSE, 0, 0);
        else if (cmd == CmdFolder) Process.Start("explorer.exe", _dataDir)?.Dispose();
        else if (cmd == CmdQuit) DestroyWindow(_hwnd);
    }

    // The UI (popup and dashboard) is a separate process that only runs while it is in use.
    // If it is already running, a named event wakes it, which is much faster than starting it.
    // page: "popup", "dashboard" or "warn". False if the UI could not be reached.
    static bool OpenUi(string page)
    {
        Flush(); // so it shows the last minute too
        AllowSetForegroundWindow(-1); // let the UI process take focus; we have the right from the tray click
        var name = page switch { "popup" => "Popup", "warn" => "Warn", _ => "Dashboard" };
        if (EventWaitHandle.TryOpenExisting(@"Local\Sundial.App." + name, out var wake))
        {
            using (wake) wake.Set();
            return true;
        }
        var exe = Path.Combine(AppContext.BaseDirectory, "Sundial.exe");
        if (File.Exists(exe))
        {
            Process.Start(new ProcessStartInfo(exe, page == "dashboard" ? "" : "--" + page) { UseShellExecute = false })?.Dispose();
            return true;
        }
        Log(new FileNotFoundException("Sundial.exe not found next to the agent", exe));
        return false;
    }

    // Time's up: a small window with "15 more minutes", so the block doesn't land unannounced in the middle of work.
    static bool ShowWarning(long appId, DateTime blockAtUtc)
    {
        try { _store.SaveSetting("block_warn", $"{appId}\t{new DateTimeOffset(blockAtUtc).ToUnixTimeMilliseconds()}"); }
        catch (SqliteException e) { Log(e); return false; }
        return OpenUi("warn");
    }

    static string Format(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{t.Minutes}m";

    static void Log(Exception e)
    {
        try { File.AppendAllText(Path.Combine(_dataDir, "agent.log"), $"{DateTime.Now:u} {e}\n"); }
        catch (IOException) { }
    }
}
