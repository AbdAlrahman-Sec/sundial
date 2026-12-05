using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;

namespace Sundial.App;

public sealed record FocusApp(long Id, string Name, string Detail, Bitmap? Icon, string Mono, bool Chosen);
public sealed record FocusRow(string When, string Detail, string Length, Thickness Separator);
public sealed record FocusView(string Subtitle, bool Running, string RunningDetail, List<FocusApp> Apps, bool HasApps, List<FocusRow> History, bool HasHistory);

// Focus sessions: pick a length and the apps to keep away, start; the agent blocks them until the time is up.
public partial class FocusPage : UserControl
{
    static readonly int[] Choices = [25, 50, 90];
    int _minutes = 25;
    readonly HashSet<long> _chosen = [];
    DateTime? _endsAt; // local, while one runs
    readonly DispatcherTimer _tick;

    public FocusPage()
    {
        InitializeComponent();
        _tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => Tick());
        // The countdown only runs while the page is on screen.
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && !IsVisible) _tick.Stop(); };
    }

    public void Load()
    {
        var settings = Data.Settings();
        if (int.TryParse(settings.GetValueOrDefault("focus_minutes"), out var m) && Choices.Contains(m)) _minutes = m;
        _chosen.Clear();
        foreach (var id in (settings.GetValueOrDefault("focus_apps") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (long.TryParse(id, out var v)) _chosen.Add(v);

        var history = Data.FocusHistory();
        var running = history.FirstOrDefault(s => s.Running);
        var all = Data.AllApps();
        var names = all.ToDictionary(a => a.Id, a => a.Name);

        // This week's apps, most used first, plus any chosen before that weren't used lately.
        var apps = all.Where(a => !a.IsWindows && (a.Week > TimeSpan.Zero || _chosen.Contains(a.Id))) // the agent never blocks Windows' own programs
            .OrderByDescending(a => _chosen.Contains(a.Id)).ThenByDescending(a => a.Week).Take(10)
            .Select(a => new FocusApp(a.Id, a.Name, a.Week > TimeSpan.Zero ? $"{Ui.Format(a.Week)} this week" : "Not used this week",
                Ui.Icon(a.IconFile), Ui.Mono(a.Name), _chosen.Contains(a.Id)))
            .ToList();

        var rows = history.Where(s => !s.Running).Select((s, i) => new FocusRow(
            $"{Ui.DayName(s.Start.Date)}, {s.Start:HH:mm}",
            (s.Length < s.Planned - TimeSpan.FromMinutes(1) ? $"Ended early · planned {Ui.Format(s.Planned)}" : "Finished")
                + (s.Blocked > 0 ? $" · kept {s.Blocked} distraction{(s.Blocked == 1 ? "" : "s")} away" : ""),
            Ui.Format(s.Length), new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList();

        var today = history.Where(s => s.Start.Date == DateTime.Today).Aggregate(TimeSpan.Zero, (t, s) => t + s.Length);
        var subtitle = today > TimeSpan.Zero ? $"{Ui.Format(today)} focused today" : "No focus yet today";

        string detail = "";
        _endsAt = null;
        if (running != null)
        {
            _endsAt = running.Start + running.Planned;
            var blocking = running.Apps.Where(names.ContainsKey).Select(id => names[id]).ToList();
            detail = $"{Ui.Format(running.Planned)} session · " + (blocking.Count == 0 ? "nothing blocked" : "blocking " + string.Join(", ", blocking));
        }

        DataContext = new FocusView(subtitle, running != null, detail, apps, apps.Count > 0, rows, rows.Count > 0);
        foreach (var b in Lengths.Children.OfType<Button>()) b.Classes.Set("on", (string?)b.Tag == _minutes.ToString());
        Tick();
        if (_endsAt != null) _tick.Start(); else _tick.Stop();
    }

    void Tick()
    {
        if (_endsAt is not { } end) return;
        var left = end - DateTime.Now;
        if (left <= TimeSpan.Zero) { Load(); return; } // finished: show it in the history
        Countdown.Text = left.TotalHours >= 1 ? left.ToString(@"h\:mm\:ss") : left.ToString(@"m\:ss");
    }

    void OnLength(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string t } || !int.TryParse(t, out var m)) return;
        _minutes = m;
        foreach (var b in Lengths.Children.OfType<Button>()) b.Classes.Set("on", b == sender);
    }

    void OnAppSwitch(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { DataContext: FocusApp app } s) return;
        if (s.IsChecked == true) _chosen.Add(app.Id); else _chosen.Remove(app.Id);
    }

    void OnStart(object? sender, RoutedEventArgs e) => Try(() =>
    {
        Data.SetSetting("focus_minutes", _minutes.ToString());
        Data.SetSetting("focus_apps", string.Join(',', _chosen));
        Data.StartFocus(_minutes, _chosen);
    });

    void OnEnd(object? sender, RoutedEventArgs e) => Try(Data.EndFocus);

    void Try(Action write)
    {
        try { write(); }
        catch (SqliteException) { } // agent busy writing for over 5 s: nothing saved, the page shows what is stored
        Load();
    }
}
