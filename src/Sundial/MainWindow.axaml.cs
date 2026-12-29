using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Sundial.App;

public sealed record HourBar(double Height, string Tip, bool Dim = false);
public sealed record LegendItem(string Name, IBrush Color, string Time);
public sealed record DayGoal(string Name, IBrush Color, double Used, string Detail);
public sealed record AppRow(long Id, string Name, string Detail, bool IsOver, string Time, Bitmap? Icon, string Mono,
    double Used, double Limit, int? LimitMinutes, Thickness Separator);
public sealed record AlertRow(string Title, string Detail, string Time, Geometry Icon, bool IsWarning, Thickness Separator);
public sealed record DayView(string DateLabel, string Title, string Total, string? Compare, Geometry? CompareArrow, List<HourBar> Hours,
    List<Fact> Facts, List<AppRow> Apps, bool HasApps, List<AlertRow> Alerts, bool HasAlerts, string AlertCount, bool CanGoNext);

public partial class MainWindow : Window
{
    const double ChartHeight = 120; // pixels for 60 minutes

    DateTime _day = DateTime.Today;
    readonly SystemStats _stats = new();
    readonly DispatcherTimer _live, _refresh;

    public MainWindow()
    {
        InitializeComponent();
        Ui.HideUntilDrawn(this);
        Load();
        var settings = Data.Settings();
        bool ask = Package.IsStore && !settings.ContainsKey("websites"); // the agent records nothing before this is answered
        if (ask)
        {
            WelcomeTitle.Text = "What should Sundial record?";
            WelcomeText.Text = "Sundial counts the time you spend in each app and keeps an eye on this PC. It can also count the time on each website: it reads your browser's address bar and saves only the site's name, never the page. Private windows of Chrome, Edge and Firefox are left out."
                + " The record stays on this PC. Sundial runs in the background and starts when you sign in to Windows. Nothing is recorded until you choose, and you can change it in Settings.";
            WelcomeStartup.Content = "Apps only";
            WelcomeOk.Content = "Apps and websites";
        }
        Welcome.IsVisible = ask || settings.GetValueOrDefault("welcome") == "1";
        WeekPage.DayPicked += day => { _day = day; Navigate("day"); };
        YearPage.DayPicked += day => { _day = day; Navigate("day"); };
        AlertsPage.Open += Navigate;
        WeekPage.Open += Navigate;
        CategoriesPage.Open += Navigate;
        BlocksPage.Open += Navigate;
        Breakdown.SeeSites += () => Navigate("sites");
        LimitButton.Changed += Reload;
        Timeline.Moved += ShowMoment;
        foreach (var line in new[] { CpuLine, MemLine, GpuLine }) line.Moved += at => Timeline.Point(at is { } t ? _day + t : null);

        _live = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Sample());
        _refresh = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => { if (!Editing) Reload(); GiveBack(); });
        SetTimers();
        Activated += (_, _) =>
        {
            if (Editing) return;
            Reload();
            // The agent saves on the focus switch that brought us here; read again once it has.
            DispatcherTimer.RunOnce(() => { if (!Editing) Reload(); }, TimeSpan.FromMilliseconds(400));
        };
    }

    // Nothing runs while minimized (coming back reloads the page), and the live numbers only while they are on screen.
    void SetTimers()
    {
        bool shown = WindowState != WindowState.Minimized;
        _refresh.IsEnabled = shown;
        _live.IsEnabled = shown && _page == "day" && _day == DateTime.Today;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != WindowStateProperty || _refresh == null) return; // null: set before the constructor ran
        SetTimers();
        if (WindowState == WindowState.Minimized) GiveBack();
    }

    long _allocated;

    // .NET keeps memory it is done with for later, 20 to 40 MB after some use of the window. Handing it back takes about 30 ms, so only when 10 MB or more was used since.
    void GiveBack()
    {
        if (GC.GetTotalAllocatedBytes() - _allocated < 10 << 20) return;
        GC.Collect(2, GCCollectionMode.Aggressive);
        _allocated = GC.GetTotalAllocatedBytes();
    }

    string _page = "day";
    bool Editing => _page is "settings" or "alertsettings" or "startup" or "changes"; // no timed reloads: pages with inputs, and the one that reads Windows' logs

    void OnWelcomeStartup(object? sender, RoutedEventArgs e)
    {
        if (Package.IsStore) { Choose("0"); return; }
        SettingsPage.SetStartup(true);
        WelcomeStartup.Content = "Opens at sign-in";
        WelcomeStartup.IsEnabled = false;
    }

    void OnWelcomeDone(object? sender, RoutedEventArgs e)
    {
        if (Package.IsStore) { Choose("1"); return; }
        SettingsPage.Save("welcome", "0"); // if the agent is busy writing, the card comes back once more
        Welcome.IsVisible = false;
    }

    // The Store version's first card: with the answer saved, the agent starts recording.
    void Choose(string websites)
    {
        if (!SettingsPage.Save("websites", websites)) return; // the agent is busy writing: the card stays for another click
        SettingsPage.Save("welcome", "0");
        Agent.Reload();
        Welcome.IsVisible = false;
    }

    void OnPrivacy(object? sender, RoutedEventArgs e) => SettingsPage.OpenPrivacy();

    void OnNav(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page }) Navigate(page);
    }

    void Navigate(string page)
    {
        // "sites" is the Apps page on its Websites tab.
        if (page is "apps" or "sites") AppsPage.ShowSites(page == "sites");
        if (page == "sites") page = "apps";
        _page = page;
        foreach (var b in Nav.Children.OfType<Button>().Append(SettingsNav)) b.Classes.Set("on", (string?)b.Tag == page);
        DayPage.IsVisible = page == "day";
        WeekPage.IsVisible = page == "week";
        YearPage.IsVisible = page == "year";
        AppsPage.IsVisible = page == "apps";
        CategoriesPage.IsVisible = page == "categories";
        SystemPage.IsVisible = page == "system";
        ChangesPage.IsVisible = page == "changes";
        StartupPage.IsVisible = page == "startup";
        LimitsPage.IsVisible = page == "limits";
        BlocksPage.IsVisible = page == "blocks";
        FocusPage.IsVisible = page == "focus";
        TestPage.IsVisible = page == "test";
        NetworkPage.IsVisible = page == "network";
        GoalsPage.IsVisible = page == "goals";
        ProjectsPage.IsVisible = page == "projects";
        AlertsPage.IsVisible = page == "alerts";
        AlertSettingsPage.IsVisible = page == "alertsettings";
        SettingsPage.IsVisible = page == "settings";
        Reload();
    }

    // Only the page on screen reads the database.
    void Reload()
    {
        SetTimers();
        switch (_page)
        {
            case "day": Load(); break;
            case "week": WeekPage.Load(); break;
            case "year": YearPage.Load(); break;
            case "apps": AppsPage.Load(); break;
            case "categories": CategoriesPage.Load(); break;
            case "system": SystemPage.Load(); break;
            case "changes": ChangesPage.Load(); break;
            case "startup": StartupPage.Load(); break;
            case "limits": LimitsPage.Load(); break;
            case "blocks": BlocksPage.Load(); break;
            case "focus": FocusPage.Load(); break;
            case "test": TestPage.Load(); break;
            case "network": NetworkPage.Load(); break;
            case "goals": GoalsPage.Load(); break;
            case "projects": ProjectsPage.Load(); break;
            case "alerts": AlertsPage.Load(); break;
            case "alertsettings": AlertSettingsPage.Load(); break;
            case "settings": SettingsPage.Load(); break;
        }
    }

    // shortcut: reads SQLite on the UI thread; it is a few ms for a day, move to a background task if history grows to months.
    void Load()
    {
        if (_day > DateTime.Today) _day = DateTime.Today;
        var d = Data.Load(_day);
        var shown = d.Apps.Take(8).ToList();
        // One scale for all bars; it also fits each limit tick.
        var max = shown.Select(a => Math.Max(a.Time.TotalMinutes, a.LimitMinutes ?? 0)).DefaultIfEmpty(1).Max();

        bool today = _day == DateTime.Today;
        var hours = d.HourMinutes.Select((m, h) => new HourBar(
            Math.Min(m, 60) / 60 * ChartHeight,
            $"{h:00}:00  {Ui.Format(TimeSpan.FromMinutes(m))}",
            today && h != DateTime.Now.Hour)).ToList();

        var apps = shown.Select((a, i) =>
        {
            var share = d.Total.TotalMinutes > 0 ? $"{a.Time.TotalMinutes / d.Total.TotalMinutes * 100:0}% of the day" : "";
            var limit = a.LimitMinutes is { } m ? TimeSpan.FromMinutes(m) : (TimeSpan?)null;
            bool over = limit is { } l && a.Time > l;
            var detail = limit is not { } lim ? share
                : over ? $"{Ui.Format(a.Time - lim)} over the {Ui.Format(lim)} limit"
                : $"Limit {Ui.Format(lim)} · {share}";
            return new AppRow(a.Id, a.Name, detail, over, Ui.Format(a.Time), Ui.Icon(a.IconFile), Ui.Mono(a.Name),
                a.Time.TotalMinutes / max, limit is { } x ? x.TotalMinutes / max : -1, a.LimitMinutes,
                new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        var alerts = d.Alerts.Select((a, i) => new AlertRow(a.Title, a.Detail, a.Time.ToString("HH:mm"),
            Ui.KindIcon(a.Kind), a.Kind is "cpu" or "memory" or "temp", new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList();

        string? compare = null;
        string arrow = "";
        if (d.Average is { } avg && d.Total > TimeSpan.Zero)
        {
            var diff = d.Total - avg;
            bool same = Math.Abs(diff.TotalMinutes) < 5;
            compare = same ? "About your 7-day average"
                : $"{Ui.Format(diff.Duration())} {(diff < TimeSpan.Zero ? "less" : "more")} than your 7-day average";
            arrow = same ? "M1.5,5 H8.5" : diff < TimeSpan.Zero ? "M5,1.5 V8.5 M2,5.5 L5,8.5 L8,5.5" : "M5,8.5 V1.5 M2,4.5 L5,1.5 L8,4.5";
        }

        // The day at a glance, beside the chart.
        var facts = new List<Fact>();
        if (d.First is { } first && d.Last is { } last)
        {
            bool live = today && DateTime.Now - last < TimeSpan.FromMinutes(5);
            facts.Add(new("Active", $"{first:HH:mm} – {(live ? "now" : last.ToString("HH:mm"))}", default));
        }
        if (d.Apps.FirstOrDefault() is { } top) facts.Add(new("Top app", $"{top.Name} · {Ui.Format(top.Time)}", default));
        var focus = Data.Focus(_day, _day.AddDays(1));
        if (focus.LongestApp != null)
            facts.Add(new("Longest stretch", $"{focus.LongestApp} · {Ui.Format(focus.Longest)}", default));
        if (d.Total >= TimeSpan.FromMinutes(30))
            facts.Add(new("App switches", $"{focus.Switches} · {focus.SwitchesPerHour:0} an hour", default));
        var busiest = Array.IndexOf(d.HourMinutes, d.HourMinutes.Max());
        if (d.HourMinutes[busiest] > 0) facts.Add(new("Busiest hour", $"{busiest:00}:00 – {(busiest + 1) % 24:00}:00", default));

        var title = today ? "Today" : _day == DateTime.Today.AddDays(-1) ? "Yesterday" : _day.ToString("dddd");
        DataContext = new DayView(_day.ToString("dddd, d MMMM"), title, Ui.Format(d.Total), compare,
            arrow == "" ? null : Geometry.Parse(arrow), hours, facts, apps, apps.Count > 0, alerts, alerts.Count > 0,
            alerts.Count == 0 ? "Alerts" : $"Alerts · {alerts.Count}", _day < DateTime.Today);
        DayBreakdown.Show(d.Apps, d.Sites ?? []);
        _focus = Data.FocusHistory(500).Where(s => s.Start.Date == _day).ToList();
        ShowTimeline(d.Timeline ?? [], d.Alerts);
        ShowGoals(d);
        ShowProjects(d);
        ShowSystem(today);
        ShowMoment(Timeline.At);
    }

    // Each goal's progress on the day shown.
    void ShowGoals(DayData d)
    {
        var goals = Data.Goals();
        GoalsCard.IsVisible = goals.Count > 0;
        if (goals.Count == 0) return;
        var focus = _focus.Sum(s => s.Length.TotalMinutes);
        DayGoals.ItemsSource = goals.Select(g =>
        {
            var done = Data.GoalDone(g, d, focus);
            return new DayGoal(g.Name, g.Kind == "focus" ? Brush("Accent") ?? Brushes.Gray : Categories.ColorOf(g.Target), Math.Clamp(done / g.Minutes, 0, 1),
                done >= g.Minutes ? $"Reached · {Ui.Format(TimeSpan.FromMinutes(done))}" : $"{Ui.Format(TimeSpan.FromMinutes(done))} of {Ui.Short(g.Minutes)}");
        }).ToList();
    }

    // Time on each project on the day shown, the bar against the day's screen time.
    void ShowProjects(DayData d)
    {
        var projects = Data.Projects();
        ProjectsCard.IsVisible = projects.Count > 0;
        if (projects.Count == 0) return;
        var mins = Data.ProjectDays(projects, _day, 1);
        var total = Math.Max(1, d.Total.TotalMinutes);
        DayProjects.ItemsSource = projects.Select(p => (p, m: mins[p.Id][0])).OrderByDescending(x => x.m)
            .Select(x => new DayGoal(x.p.Name, Brushes.Transparent, Math.Clamp(x.m / Math.Max(total, mins.Values.Max(v => v[0])), 0, 1),
                x.m < 1 ? "–" : Ui.Format(TimeSpan.FromMinutes(x.m)))).ToList();
    }

    List<Stretch> _stretches = [];
    List<AlertItem> _alerts = [];
    List<FocusSession> _focus = [];

    void ShowTimeline(List<Stretch> stretches, List<AlertItem> alerts)
    {
        (_stretches, _alerts) = (stretches, alerts);
        TimelineCard.IsVisible = stretches.Count > 0;
        Timeline.Show(stretches, _day, _focus.Select(f => (f.Start, f.Start + f.Length)).ToList(), alerts.Select(a => a.Time).ToList());
        TimelineNote.Text = stretches.Count == 0 ? "" : $"{stretches[0].Start:HH:mm} – {stretches.Max(s => s.End):HH:mm}";
        TimelineLegend.ItemsSource = stretches.GroupBy(s => s.Category)
            .Select(g => (Name: g.Key, Time: g.Aggregate(TimeSpan.Zero, (t, s) => t + (s.End - s.Start))))
            .OrderByDescending(c => c.Time)
            .Select(c => new LegendItem(c.Name, Categories.ColorOf(c.Name), Ui.Format(c.Time)))
            .Concat(_focus.Count == 0 ? [] : [new LegendItem("Focus sessions", Brush("Accent") ?? Brushes.Gray, Ui.Format(TimeSpan.FromMinutes(_focus.Sum(f => f.Length.TotalMinutes))))])
            .Concat(alerts.Count == 0 ? [] : [new LegendItem("Alerts", Brush("Muted") ?? Brushes.Gray, $"{alerts.Count}")]).ToList();
    }

    // The minute the line is on: in words under the timeline, and marked on each of the charts.
    void ShowMoment(DateTime? at)
    {
        MomentHint.IsVisible = at == null;
        Moment.IsVisible = at != null;
        if (at is not { } t)
        {
            CpuLine.Mark = MemLine.Mark = GpuLine.Mark = null;
            Timeline.Spoken = "";
            return;
        }
        var m = Data.Minute(t);
        var (app, note) = Words(t, m, _stretches, _focus, _alerts);
        (MomentTime.Text, MomentApp.Text, MomentNote.Text) = ($"{t:HH:mm}", app, note);
        static string Load(double? v) => v is { } x ? $"{x * 100:0}%" : "–";
        List<Fact> load = [new("CPU", Load(m.Cpu), default), new("Memory", Load(m.Mem), default), new("GPU", Load(m.Gpu), default)];
        bool roomy = Timeline.Bounds.Width > 600; // in a small window the app's name needs the room more
        if (roomy && m.CpuTemp is { } c) load.Add(new("CPU temp", $"{c:0}°", default));
        if (roomy && m.GpuTemp is { } g) load.Add(new("GPU temp", $"{g:0}°", default));
        MomentLoad.ItemsSource = load;
        (TimeSpan, string)? Mark(double? v) => v == null ? null : (t.TimeOfDay, $"{t:HH:mm} · {Load(v)}");
        (CpuLine.Mark, MemLine.Mark, GpuLine.Mark) = (Mark(m.Cpu), Mark(m.Mem), Mark(m.Gpu));
        Timeline.Spoken = string.Join(", ", load.Select(f => $"{f.Label} {f.Value}").Prepend(note).Prepend(app).Prepend($"{t:HH:mm}").Where(s => s != ""));
    }

    // Who was in front in that minute, and what else belongs to it: a focus session, an alert within two minutes, and since when the app was there.
    public static (string App, string Note) Words(DateTime t, MinuteData m, List<Stretch> stretches, List<FocusSession> focus, List<AlertItem> alerts)
    {
        var notes = new List<string>();
        if (focus.Find(f => f.Start < t.AddMinutes(1) && f.Start + f.Length > t) is { } f)
            notes.Add($"Focus session, minute {Math.Clamp((int)(t - f.Start).TotalMinutes + 1, 1, (int)f.Planned.TotalMinutes)} of {f.Planned.TotalMinutes:0}");
        if (alerts.Where(a => (a.Time - t).Duration() <= TimeSpan.FromMinutes(2)).MinBy(a => (a.Time - t).Duration()) is { } alert) notes.Add($"{alert.Time:HH:mm} {alert.Title}");
        if (m.App == null)
        {
            if (m.Mem == null) notes.Add("The PC was off or asleep, or Sundial wasn't running");
            return (m.Mem == null ? "Nothing recorded" : "Away from the PC", string.Join(" · ", notes));
        }
        if (stretches.Where(s => s.App == m.App && s.Start < t.AddMinutes(1) && s.End > t).MaxBy(s => s.End - s.Start) is { } s)
            notes.Add($"In front {s.Start:HH:mm} – {s.End:HH:mm}, {Ui.Format(s.End - s.Start)}");
        return (m.Site == null ? m.App : $"{m.App} · {m.Site}", string.Join(" · ", notes));
    }

    // The whole day's CPU, memory and GPU from the agent's samples. Today the big numbers stay live (Sample); other days show the average.
    void ShowSystem(bool today)
    {
        var s = Data.System(_day);
        CpuLine.Show(s.Points.Select(p => (p.At, p.Cpu)).ToList());
        MemLine.Show(s.Points.Select(p => (p.At, p.Mem)).ToList());
        GpuLine.Show(s.Points.Where(p => p.Gpu != null).Select(p => (p.At, p.Gpu!.Value)).ToList());
        string Note(SysSummary? x) => x is not { } v ? (today ? "Recording since the agent started" : "Nothing recorded this day")
            : $"Avg {v.Average * 100:0}% · peak {v.Peak * 100:0}% at {v.PeakAt:HH:mm}";
        CpuNote.Text = Note(s.Cpu);
        MemNote.Text = Note(s.Mem);
        GpuNote.Text = Note(s.Gpu);
        SystemNote.Text = today ? "Live · today" : "Whole day";
        LiveDot.IsVisible = today;
        CpuLine.Stroke = MemLine.Stroke = GpuLine.Stroke = Brush("Spark");
        if (today) { Sample(); return; }
        CpuValue.Text = s.Cpu is { } c ? $"{c.Average * 100:0}%" : "–";
        MemValue.Text = s.Mem is { } m ? $"{m.Average * 100:0}%" : "–";
        MemLabel.Text = "Memory";
        GpuValue.Text = s.Gpu is { } g ? $"{g.Average * 100:0}%" : "–";
    }

    // Live numbers, while today is on screen.
    void Sample()
    {
        var cpu = _stats.Cpu();
        var (used, total) = _stats.Memory();
        var gpu = _stats.Gpu();
        if (_day != DateTime.Today) return;
        CpuValue.Text = $"{cpu * 100:0}%";
        MemValue.Text = $"{used:0.0} GB · {used / total * 100:0}%";
        MemLabel.Text = $"Memory of {total:0} GB";
        GpuValue.Text = gpu is { } g ? $"{g * 100:0}%" : "n/a";
    }

    IBrush? Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) ? v as IBrush : null;

    void OnPrev(object? sender, RoutedEventArgs e) { _day = _day.AddDays(-1); Reload(); }
    void OnNext(object? sender, RoutedEventArgs e) { _day = _day.AddDays(1); Reload(); }
    void OnToday(object? sender, RoutedEventArgs e) { _day = DateTime.Today; Reload(); }

    protected override void OnClosed(EventArgs e)
    {
        _live.Stop();
        _refresh.Stop();
        _stats.Dispose();
        LimitButton.Changed -= Reload;
        base.OnClosed(e);
    }
}
