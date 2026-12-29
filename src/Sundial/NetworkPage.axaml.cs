using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace Sundial.App;


// One program. Updated in place each second, so a tooltip stays open while its row changes.
public sealed class NetRow(string name, string exe, Bitmap? icon) : INotifyPropertyChanged
{
    public string Name => name;
    public string Exe => exe;
    public Bitmap? Icon => icon;
    public string Mono { get; } = Ui.Mono(name);
    public string Count { get; private set; } = "";
    public string? Remotes { get; private set; }
    public string Down { get; private set; } = "";
    public string Up { get; private set; } = "";
    public string Used { get; private set; } = "";
    public double Recent; // Mbps, fading over some seconds: the list's order doesn't jump with every burst

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Set(int connections, List<string> remotes, (double Down, double Up)? speed, double usedBytes = 0)
    {
        Used = speed == null ? "" : Size(usedBytes);
        Count = connections switch { 0 => "", 1 => "1 connection", _ => $"{connections} connections" };
        Remotes = remotes.Count == 0 ? null : string.Join("\n", remotes.Take(12)) + (remotes.Count > 12 ? $"\nand {remotes.Count - 12} more" : "");
        Down = speed is { } d ? "↓ " + Short(d.Down) : "";
        Up = speed is { } u ? "↑ " + Short(u.Up) : "";
        Recent = speed is { } s ? Recent * 0.8 + (s.Down + s.Up) * 0.2 : 0;
        PropertyChanged?.Invoke(this, new(null)); // all of it
    }

    // Data moved since speeds were turned on.
    public static string Size(double bytes) => bytes < 1 << 20 ? "<1 MB" : bytes < 1 << 30 ? $"{bytes / (1 << 20):0} MB" : $"{bytes / (1 << 30):0.0} GB";

    static string Short(double mbps) => mbps <= 0 ? "–" : mbps < 0.1 ? "<0.1 Mbps" : Net.Speed(mbps);
}

public sealed record NetworkView(bool Running, string Caption, string Headline, string Note, bool HasResult,
    List<TestStat> Stats, List<TestFinding> Findings, ObservableCollection<NetRow> Apps, bool HasApps,
    string SpeedButton, string AppsNote);

// The Network page: check the connection on a click, and see which programs are connected.
public partial class NetworkPage : UserControl
{
    string? _status, _problem; // _status: what a running check is doing
    NetCheck? _result;
    DateTime _when;
    readonly ObservableCollection<NetRow> _apps = [];
    readonly Dictionary<int, (string Name, string Exe, Bitmap? Icon)> _programs = []; // by process id, so a live update doesn't look them up again
    CancellationTokenSource? _meter; // set while speeds are on
    readonly Dictionary<string, double> _used = new(StringComparer.OrdinalIgnoreCase); // bytes per exe since speeds were turned on
    string? _meterProblem;

    public NetworkPage()
    {
        InitializeComponent();
        Speeds.IsVisible = !Package.IsStore; // they need admin permission
        DetachedFromVisualTree += (_, _) => _meter?.Cancel(); // the window closed: the meter ends with it
    }

    public void Load()
    {
        _programs.Clear(); // Windows reuses process ids
        if (_meter == null) ShowApps(null);
        Show();
    }

    void Show()
    {
        var stats = new List<TestStat>();
        var findings = new List<TestFinding>();
        string caption = "CHECK", headline = "How's your internet?";
        string note = _problem ?? "Checks your Wi-Fi, router and provider, then runs a speed test with Cloudflare's server. Takes about 25 seconds and uses up to 600 MB on a fast line.";
        if (_status != null) (caption, headline, note) = ("CHECKING", _status, "Pause downloads and streams for a true result.");
        else if (_result is { } c)
        {
            var (verdict, found) = Net.Judge(c);
            (caption, headline) = ($"CHECKED AT {_when:HH:mm}", verdict);
            note = $"Used {c.UsedMb:0} MB" + (c.Vpn ? " · VPN on" : "");
            static string Answer(PingStats p) => $"varies by {Net.Ms(p.Jitter)}" + (p.Loss > 0 ? $"\n{p.Loss * 100:0}% lost" : "");
            stats = [
                new("DOWNLOAD", c.Down is { } d ? Net.Speed(d) : "–", "how fast things arrive"),
                new("UPLOAD", c.Up is { } u ? Net.Speed(u) : "–", "how fast you send"),
                new(c.Wifi ? "WI-FI" : "CABLE", c.WifiInfo is { } w ? $"{w.Signal}%" : $"{c.LinkMbps:0} Mbps",
                    c.WifiInfo is { } wi ? $"signal · {c.LinkMbps:0} Mbps link" + (wi.Band != null ? $" · {wi.Band}" : "")
                    : c.Wifi ? "link speed\nsignal: turn on location access in Windows" : "link speed"),
                new("TO YOUR ROUTER", c.Router is { } r ? Net.Ms(r.Median) : "–", c.Router is { } r2 ? Answer(r2) : "it doesn't answer pings"),
                new("TO THE INTERNET", c.Internet is { } i ? Net.Ms(i.Median) : "–", c.Internet is { } i2 ? Answer(i2) : "no answer"),
                new("WHILE DOWNLOADING", c.BusyPing is { } b ? Net.Ms(b) : "–", "answer time when the line is busy"
                    + (c.DnsMs is { } dns ? $"\nsite lookup: {Net.Ms(dns)}" : "")),
            ];
            findings = found.Select((f, n) => new TestFinding(f.Title, f.Detail, TestPage.Icon(f.Level), TestPage.Color(this, f.Level), new Thickness(0, n == 0 ? 0 : 0.5, 0, 0))).ToList();
        }
        DataContext = new NetworkView(_status != null, caption, headline, note, _status == null && _result != null, stats, findings, _apps, _apps.Count > 0,
            _meter != null ? "Stop" : "Show speeds",
            _meterProblem ?? (_meter != null ? "Live speeds, busiest first, then how much each has moved since you turned this on. Traffic inside your home network isn't counted. Point at a row to see the addresses."
                : Package.IsStore ? "Point at a row to see the addresses."
                : "Point at a row to see the addresses. Show speeds asks for admin permission, because Windows only tells admin programs how much each app uses."));
    }

    async void OnCheck(object? sender, RoutedEventArgs e)
    {
        if (_status != null) return;
        (_status, _problem, _result) = ("Starting", null, null);
        Show();
        try
        {
            _result = await Net.RunAsync(s => { _status = s; Show(); });
            _when = DateTime.Now;
            if (_result == null) _problem = "No network found. Connect to Wi-Fi or plug in a cable, then check again.";
        }
        catch (Exception x) { _problem = $"The check stopped: {x.Message}"; } // async void: an escaped exception would close the app
        _status = null;
        Show();
    }

    // The agent counts each program's traffic, elevated, and sends it here every second until we close the pipe.
    async void OnSpeeds(object? sender, RoutedEventArgs e)
    {
        if (_meter != null) { _meter.Cancel(); return; }
        using var stop = _meter = new CancellationTokenSource();
        _meterProblem = null;
        _used.Clear();
        try
        {
            var name = "Sundial.Net." + Guid.NewGuid().ToString("N");
            using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Sundial.Agent.exe"), "--net " + name) { UseShellExecute = true, Verb = "runas" })?.Dispose();
            stop.CancelAfter(TimeSpan.FromSeconds(15));
            try { await pipe.WaitForConnectionAsync(stop.Token); }
            catch (OperationCanceledException) { _meterProblem = "Live speeds didn't start. Try again."; return; }
            stop.CancelAfter(Timeout.Infinite);
            Show();
            using var reader = new StreamReader(pipe);
            while (await reader.ReadLineAsync(stop.Token) is { } line)
            {
                if (line.StartsWith("error ")) { _meterProblem = $"Windows didn't allow live speeds ({line})."; return; }
                if (IsEffectivelyVisible) ShowApps(Net.Speeds(line));
            }
            _meterProblem = "Live speeds stopped. Try again.";
        }
        catch (OperationCanceledException) { } // Stop, or the window closed
        catch (Win32Exception x) { _meterProblem = x.NativeErrorCode == 1223 ? "Live speeds need admin permission." : $"Live speeds couldn't start: {x.Message}"; }
        catch (IOException x) { _meterProblem = $"Live speeds stopped: {x.Message}"; }
        finally
        {
            _meter = null;
            ShowApps(null);
            Show();
        }
    }

    // Connected programs, all processes of one exe together: the busiest first while speeds are on, else the most connections.
    void ShowApps(Dictionary<int, (double Down, double Up)>? speeds)
    {
        var connected = Net.Connected().ToDictionary(n => n.Pid);
        Dictionary<string, AppTotal>? known = null;
        (string Name, string Exe, Bitmap? Icon) Program(int pid)
        {
            if (_programs.TryGetValue(pid, out var p)) return p;
            known ??= Data.AllApps().GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.First());
            return _programs[pid] = Describe(pid, known);
        }
        var found = connected.Keys.Union(speeds?.Keys ?? Enumerable.Empty<int>())
            .GroupBy(pid => Program(pid).Exe, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var p = g.Select(Program).OrderByDescending(x => x.Icon != null).First(); // two programs can share a file name: show the one Sundial knows
                var row = _apps.FirstOrDefault(r => string.Equals(r.Exe, p.Exe, StringComparison.OrdinalIgnoreCase)) ?? new NetRow(p.Name, p.Exe, p.Icon);
                var nets = g.Select(pid => connected.GetValueOrDefault(pid)).OfType<NetApp>().ToList();
                int count = nets.Sum(n => n.Connections);
                (double Down, double Up)? speed = speeds == null ? null
                    : (g.Sum(pid => speeds.GetValueOrDefault(pid).Down), g.Sum(pid => speeds.GetValueOrDefault(pid).Up));
                // shortcut: a reading is taken as one second's worth (the agent sends one a second); carry the real interval if totals ever need to be exact.
                if (speed is { } s) _used[p.Exe] = _used.GetValueOrDefault(p.Exe) + (s.Down + s.Up) * 125_000;
                row.Set(count, nets.SelectMany(n => n.Remotes).Distinct().ToList(), speed, _used.GetValueOrDefault(p.Exe));
                return (Row: row, Count: count);
            }).ToList();
        // A program between two bursts stays a few seconds, so rows don't blink in and out.
        if (speeds != null)
            foreach (var quiet in _apps.Except(found.Select(x => x.Row)).Where(x => x.Recent > 0.001).ToList())
            {
                quiet.Set(0, [], (0, 0), _used.GetValueOrDefault(quiet.Exe));
                found.Add((quiet, 0));
            }
        var rows = found.OrderByDescending(x => Math.Round(x.Row.Recent, 1)).ThenByDescending(x => x.Count).ThenBy(x => x.Row.Exe, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Row).ToList();

        // Only rows that moved, came or went are touched.
        for (int i = 0; i < rows.Count; i++)
        {
            if (i < _apps.Count && _apps[i] == rows[i]) continue;
            _apps.Remove(rows[i]);
            _apps.Insert(i, rows[i]);
        }
        while (_apps.Count > rows.Count) _apps.RemoveAt(_apps.Count - 1);
    }

    static (string Name, string Exe, Bitmap? Icon) Describe(int pid, Dictionary<string, AppTotal> known)
    {
        var path = TestPage.ImagePath(pid);
        string exe;
        try { exe = path != null ? Path.GetFileName(path) : Process.GetProcessById(pid).ProcessName; }
        catch (ArgumentException) { return ("Closed programs", "", null); } // exited while we looked
        var app = path != null ? known.GetValueOrDefault(Categories.AppKey(TestPage.Stored(path))) : null;
        string? about = null;
        try { about = path != null ? FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() : null; } catch (FileNotFoundException) { }
        return (app?.Name ?? (string.IsNullOrEmpty(about) ? exe : about), exe, Ui.Icon(app?.IconFile));
    }
}
