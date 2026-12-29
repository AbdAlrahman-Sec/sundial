using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Sundial.App;

public sealed record TestApp(int Pid, string Name, string Title, Bitmap? Icon, string Mono, bool Chosen);
public sealed record TestStat(string Label, string Value, string Sub = "");
public sealed record TestFinding(string Title, string Detail, Geometry Icon, IBrush Color, Thickness Separator);
public sealed record TestRow(string File, string App, string Verdict, string When, bool Shown, string Fps = "");
public sealed record TestView(bool Picking, List<TestApp> Apps, bool HasApps, bool CanStart, string? Problem,
    bool Running, string RunTitle, string Left, List<TestStat> Live,
    bool HasResult, string ResultTitle, string Verdict, string? FpsNote, List<TestStat> Stats, List<TestFinding> Findings,
    List<TestRow> History, bool HasHistory);

// What the agent's test run writes (see Bench in the agent), read back.
public sealed record TestSample(double T, double Cpu, double Core, double? Gpu, double Mem, double MemTotal, double AppMem, double? CpuT, double? GpuT, double? Fps);
public sealed record TestRun(string File, string App, DateTime When, int Seconds, bool Done, string? FpsError, double? Fps, double? Low,
    string Verdict, List<(string Level, string Title, string Detail)> Findings, List<TestSample> Samples)
{
    public static TestRun? Read(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllBytes(file));
            var r = doc.RootElement;
            static double? N(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
            static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var when = DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var w)
                ? w : System.IO.File.GetLastWriteTime(file);
            return new TestRun(file, S(r, "app") ?? "", when, (int)(N(r, "seconds") ?? 0), r.GetProperty("done").GetBoolean(), S(r, "fpsError"),
                N(r, "fps"), N(r, "low"), S(r, "verdict") ?? "",
                r.GetProperty("findings").EnumerateArray().Select(f => (S(f, "level") ?? "", S(f, "title") ?? "", S(f, "detail") ?? "")).ToList(),
                r.GetProperty("samples").EnumerateArray().Select(s => new TestSample(N(s, "t") ?? 0, N(s, "cpu") ?? 0, N(s, "core") ?? 0, N(s, "gpu"),
                    N(s, "mem") ?? 0, N(s, "memTotal") ?? 1, N(s, "appMem") ?? 0, N(s, "cpuT"), N(s, "gpuT"), N(s, "fps"))).ToList());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }
}

// The Test tab: run the agent's test on an open app, follow it live, read what held the app back.
public partial class TestPage : UserControl
{
    static string Dir => Path.Combine(Data.Dir, "tests");

    int _minutes = 5;
    int? _pid;
    string? _running, _shown, _problem;
    DateTime _startedAt;
    readonly DispatcherTimer _tick;

    public TestPage()
    {
        InitializeComponent();
        if (Package.IsStore) // counting frames needs admin permission
        {
            AdminNote.IsVisible = false;
            Intro.Text = Intro.Text!.Replace("memory, temperatures and frame rate", "memory and temperatures");
        }
        _tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => Tick());
    }

    // A test's frame rate, and how it moved since that app's test before: "72 fps · up 8".
    public static string FpsNote(double? fps, double? before) => fps is not { } f ? ""
        : $"{f:0} fps" + (before is not { } b ? "" : Math.Round(f) - Math.Round(b) is var d && d > 0 ? $" · up {d:0}" : d < 0 ? $" · down {-d:0}" : " · same as before");

    public void Load()
    {
        // A test still writing (the dashboard may have been closed and opened again meanwhile).
        if (_running == null && Directory.Exists(Dir))
            _running = Directory.GetFiles(Dir, "*.json").Where(f => DateTime.Now - File.GetLastWriteTime(f) < TimeSpan.FromSeconds(5))
                .FirstOrDefault(f => TestRun.Read(f) is { Done: false });
        if (_running != null) _tick.Start();
        Show();
    }

    void Show()
    {
        var run = _running != null ? TestRun.Read(_running) : null;
        var shown = _running == null && _shown != null ? TestRun.Read(_shown) : null;
        bool picking = _running == null && shown == null;
        var apps = picking ? OpenApps(_pid) : [];
        if (_pid != null && apps.All(a => a.Pid != _pid)) _pid = null; // closed meanwhile

        // The last 10 are listed; a few more are read so each can be set against the same app's test before it.
        var past = !Directory.Exists(Dir) ? [] : Directory.GetFiles(Dir, "*.json").OrderByDescending(f => f).Take(30)
            .Select(TestRun.Read).OfType<TestRun>().Where(t => t.Done).ToList();
        var history = past.Take(10).Select((t, i) => new TestRow(t.File, t.App, t.Verdict, $"{Ui.DayName(t.When.Date)}, {t.When:HH:mm}", t.File == _shown,
            FpsNote(t.Fps, past.Skip(i + 1).FirstOrDefault(p => p.App == t.App && p.Fps != null)?.Fps))).ToList();

        string runTitle = "", left = "";
        var live = new List<TestStat>();
        if (_running != null)
        {
            runTitle = run == null ? "STARTING THE TEST" : $"TESTING {run.App.ToUpperInvariant()}";
            var elapsed = run?.Samples.LastOrDefault()?.T ?? 0;
            var remaining = TimeSpan.FromSeconds(Math.Max(0, (run?.Seconds ?? _minutes * 60) - elapsed));
            left = remaining.ToString(@"m\:ss");
            var s = run?.Samples.LastOrDefault();
            live = [
                new("Frame rate", s?.Fps is { } f ? $"{f:0} fps" : run?.FpsError != null ? "Off" : "–", run?.FpsError != null ? "Needs admin" : ""),
                new("Processor", s != null ? Pct(s.Core) : "–", s == null ? "" : "busiest core" + (s.CpuT is { } ct ? $" · {ct:0}°" : "")),
                new("Graphics card", s?.Gpu is { } g ? Pct(g) : "–", s?.GpuT is { } gt ? $"busy · {gt:0}°" : "busy"),
                new("Memory", s != null ? $"{s.AppMem:0.0} GB" : "–", s != null ? $"PC: {s.Mem:0.0} of {s.MemTotal:0} GB" : ""),
            ];
            if (Package.IsStore) live.RemoveAt(0);
        }

        var stats = new List<TestStat>();
        var findings = new List<TestFinding>();
        string resultTitle = "", verdict = "";
        string? fpsNote = null;
        if (shown != null)
        {
            resultTitle = $"{shown.App.ToUpperInvariant()} · {Ui.DayName(shown.When.Date).ToUpperInvariant()}, {shown.When:HH:mm}";
            verdict = shown.Verdict;
            fpsNote = Package.IsStore ? null : shown.FpsError;
            var s = shown.Samples.Count > 30 ? shown.Samples.Where(x => x.T > 10).ToList() : shown.Samples; // as the agent's analysis
            if (s.Count > 0)
            {
                var gpus = s.Where(x => x.Gpu != null).Select(x => x.Gpu!.Value).ToList();
                var peak = s.MaxBy(x => x.Mem / x.MemTotal)!;
                double? cpuT = s.Max(x => x.CpuT), gpuT = s.Max(x => x.GpuT);
                stats = [
                    new("Frame rate", shown.Fps is { } f ? $"{f:0} fps" : "–",
                        shown.Low is { } l ? $"on average\n1% low: {l:0} fps" : shown.FpsError != null ? "not counted" : "no frames seen"),
                    new("Processor", Pct(s.Average(x => x.Core)), "busiest core, on average" + (cpuT is { } c ? $"\npeak {c:0}°" : "")),
                    new("Graphics card", gpus.Count > 0 ? Pct(gpus.Average()) : "–", "busy, on average" + (gpuT is { } g ? $"\npeak {g:0}°" : "")),
                    new("Memory", $"{s.Max(x => x.AppMem):0.0} GB", $"used by {shown.App}\nwhole PC: {peak.Mem:0.0} of {peak.MemTotal:0} GB"),
                ];
                if (Package.IsStore && shown.Fps == null) stats.RemoveAt(0); // one brought along from the download can have it
            }
            findings = shown.Findings.Select((f, i) => new TestFinding(f.Title, f.Detail, Icon(f.Level), Color(f.Level), new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList();
        }

        DataContext = new TestView(picking, apps, apps.Count > 0, _pid != null, _problem,
            _running != null, runTitle, left, live,
            shown != null, resultTitle, verdict, fpsNote, stats, findings, history, history.Count > 0);
        foreach (var b in Lengths.Children.OfType<Button>()) b.Classes.Set("on", (string?)b.Tag == _minutes.ToString());
    }

    void Tick()
    {
        if (_running == null) { _tick.Stop(); return; }
        var run = TestRun.Read(_running);
        if (run?.Done == true) { _shown = _running; _running = null; _tick.Stop(); }
        else if (run == null && DateTime.Now - _startedAt > TimeSpan.FromSeconds(20))
        {
            _problem = "The test didn't start. Try again, or restart Sundial.";
            _running = null;
            _tick.Stop();
        }
        Show();
    }

    static string Pct(double v) => $"{v * 100:0}%";

    internal static Geometry Icon(string level) => Geometry.Parse(level switch
    {
        "limit" => "M2,12 A6,6 0 0 1 14,12 M8,12 L11,7.5",
        "warn" => "M8,2.5 L14,13.5 L2,13.5 Z M8,6.5 L8,9.5 M8,11.5 L8,11.6",
        "note" => "M8,2 A6,6 0 1 0 8.01,2 M8,7.5 L8,11 M8,5 L8,5.1",
        _ => "M3.5,8.5 L6.5,11.5 L12.5,4.5",
    });

    IBrush Color(string level) => Color(this, level);

    internal static IBrush Color(Control on, string level) =>
        (on.TryFindResource(level switch { "limit" => "Accent", "warn" => "Alert", _ => "Muted" }, on.ActualThemeVariant, out var b) ? b as IBrush : null) ?? Brushes.Gray;

    // Open apps with a window, the ones Sundial knows first (with their icons), most used today first.
    static List<TestApp> OpenApps(int? chosen)
    {
        var known = Data.AllApps().GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.First());
        var list = new List<(TestApp App, TimeSpan Today)>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.MainWindowHandle == 0 || string.IsNullOrWhiteSpace(p.MainWindowTitle)) continue;
                    if (p.ProcessName is "Sundial" or "Sundial.Agent" or "explorer" or "ApplicationFrameHost" or "TextInputHost" or "SystemSettings" or "msedgewebview2") continue; // the last: a helper window inside another app
                    var path = ImagePath(p.Id);
                    var app = path != null ? known.GetValueOrDefault(Categories.AppKey(Stored(path))) : null;
                    var description = path != null ? FileVersionInfo.GetVersionInfo(path).FileDescription : null;
                    var product = path != null ? FileVersionInfo.GetVersionInfo(path).ProductName : null;
                    var name = app?.Name ?? new[] { description, product }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? p.ProcessName;
                    list.Add((new TestApp(p.Id, name, p.MainWindowTitle, Ui.Icon(app?.IconFile), Ui.Mono(name), p.Id == chosen), app?.Today ?? TimeSpan.Zero));
                }
                catch (InvalidOperationException) { } // exited while we looked
            }
        }
        return list.OrderByDescending(x => x.Today).ThenBy(x => x.App.Name, StringComparer.OrdinalIgnoreCase).Select(x => x.App).ToList();
    }

    // The exe's path with the least access Windows allows, so it works for elevated apps and anti-cheat-protected games too.
    internal static string? ImagePath(int pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, 0, (uint)pid);
        if (h == 0) return null;
        try
        {
            var buf = new ushort[1024]; // UTF-16; ushort because char needs runtime marshalling
            uint size = (uint)buf.Length;
            return QueryFullProcessImageNameW(h, 0, ref buf[0], ref size) != 0
                ? new string(System.Runtime.InteropServices.MemoryMarshal.Cast<ushort, char>(buf.AsSpan(0, (int)size))) : null;
        }
        finally { CloseHandle(h); }
    }

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")] private static partial nint OpenProcess(uint access, int inherit, uint pid);
    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")] private static partial int CloseHandle(nint h);
    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")] private static partial int QueryFullProcessImageNameW(nint h, uint flags, ref ushort name, ref uint size);

    // As the agent stores an app's path (Store.Key): version numbers in folder names become *, so an updated app stays one app.
    internal static string Stored(string path)
    {
        var dir = Path.GetDirectoryName(path);
        return string.IsNullOrEmpty(dir) ? path : Path.Combine(System.Text.RegularExpressions.Regex.Replace(dir, @"\d+(\.\d+)+", "*"), Path.GetFileName(path));
    }

    void OnLength(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string t } || !int.TryParse(t, out var m)) return;
        _minutes = m;
        foreach (var b in Lengths.Children.OfType<Button>()) b.Classes.Set("on", b == sender);
    }

    void OnPick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TestApp app }) _pid = app.Pid;
        Show();
    }

    // Elevated so frames can be counted; if the admin prompt is declined, the same test without FPS.
    void OnStart(object? sender, RoutedEventArgs e)
    {
        if (_pid is not { } pid || (DataContext as TestView)?.Apps.FirstOrDefault(a => a.Pid == pid) is not { } app) return;
        var exe = Path.Combine(AppContext.BaseDirectory, "Sundial.Agent.exe");
        Directory.CreateDirectory(Dir);
        var file = Path.Combine(Dir, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json");
        var args = $"--bench {pid} {_minutes * 60} \"{file}\" \"{app.Name.Replace("\"", "")}\"";
        _problem = null;
        try
        {
            try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = !Package.IsStore, Verb = Package.IsStore ? "" : "runas" })?.Dispose(); }
            catch (Win32Exception x) when (x.NativeErrorCode == 1223) // the admin prompt was declined
            { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false })?.Dispose(); }
        }
        catch (Win32Exception x) { _problem = $"The test couldn't start: {x.Message}"; Show(); return; }
        _running = file;
        _startedAt = DateTime.Now;
        _tick.Start();
        Show();
    }

    void OnStop(object? sender, RoutedEventArgs e)
    {
        if (_running == null) return;
        try { File.WriteAllText(_running + ".stop", ""); } catch (IOException) { }
    }

    void OnNew(object? sender, RoutedEventArgs e) { _shown = null; Show(); }

    void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TestRow row }) _shown = row.File;
        Show();
    }
}
