using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace Sundial.App;

public sealed record NetRow(string Name, string Exe, Bitmap? Icon, string Mono, string Count, string Remotes);
public sealed record NetworkView(bool Running, string Caption, string Headline, string Note, bool HasResult,
    List<TestStat> Stats, List<TestFinding> Findings, List<NetRow> Apps, bool HasApps);

// The Network page: check the connection on a click, and see which programs are connected.
public partial class NetworkPage : UserControl
{
    string? _status, _problem; // _status: what a running check is doing
    NetCheck? _result;
    DateTime _when;
    List<NetRow> _apps = [];

    public NetworkPage() => InitializeComponent();

    public void Load()
    {
        _apps = Apps();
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
        DataContext = new NetworkView(_status != null, caption, headline, note, _status == null && _result != null, stats, findings, _apps, _apps.Count > 0);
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

    // Connected programs, all processes of one exe together, most connections first.
    static List<NetRow> Apps()
    {
        var known = Data.AllApps().GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.First());
        return Net.Connected().Select(n =>
        {
            var path = TestPage.ImagePath(n.Pid);
            var app = path != null ? known.GetValueOrDefault(Categories.AppKey(TestPage.Stored(path))) : null;
            string exe;
            try { exe = path != null ? Path.GetFileName(path) : Process.GetProcessById(n.Pid).ProcessName; }
            catch (ArgumentException) { exe = "closed"; } // exited while we looked
            string? about = null;
            try { about = path != null ? FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() : null; } catch (FileNotFoundException) { }
            return (Net: n, Exe: exe, Name: app?.Name ?? (string.IsNullOrEmpty(about) ? exe : about), app?.IconFile);
        }).GroupBy(x => x.Exe, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(g => g.Sum(x => x.Net.Connections)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        .Select(g =>
        {
            int count = g.Sum(x => x.Net.Connections);
            var remotes = g.SelectMany(x => x.Net.Remotes).Distinct().ToList();
            return new NetRow(g.First().Name, g.Key, Ui.Icon(g.First().IconFile), Ui.Mono(g.First().Name), count == 1 ? "1 connection" : $"{count} connections",
                string.Join("\n", remotes.Take(12)) + (remotes.Count > 12 ? $"\nand {remotes.Count - 12} more" : ""));
        }).ToList();
    }
}
