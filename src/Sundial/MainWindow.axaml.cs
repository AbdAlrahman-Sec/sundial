using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Sundial.App;

public sealed record HourBar(double Height, string Tip);
public sealed record AppRow(long Id, string Name, string Detail, bool IsOver, string Time, Bitmap? Icon, string Mono,
    double Used, double Limit, bool HasLimit, Thickness Separator);
public sealed record AlertRow(string Title, string Detail, string Time, Thickness Separator);
public sealed record DayView(string DateLabel, string Title, string Total, string? Compare, List<HourBar> Hours, List<AppRow> Apps, bool HasApps,
    List<AlertRow> Alerts, bool HasAlerts, string AlertCount, bool CanGoNext);

public partial class MainWindow : Window
{
    const double ChartHeight = 120; // pixels for 60 minutes

    DateTime _day = DateTime.Today;
    readonly SystemStats _stats = new();
    readonly DispatcherTimer _live, _refresh;
    readonly Dictionary<string, Bitmap?> _icons = new();

    public MainWindow()
    {
        InitializeComponent();
        Load();
        UpdateThemeButtons();

        _live = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Sample());
        _refresh = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => Load());
        _live.Start();
        _refresh.Start();
        Activated += (_, _) => Load();
    }

    // shortcut: reads SQLite on the UI thread; it is a few ms for a day, move to a background task if history grows to months.
    void Load()
    {
        if (_day > DateTime.Today) _day = DateTime.Today;
        var d = Data.Load(_day);
        var shown = d.Apps.Take(8).ToList();
        // One scale for all bars; it also fits each limit tick.
        var max = shown.Select(a => Math.Max(a.Time.TotalMinutes, a.LimitMinutes ?? 0)).DefaultIfEmpty(1).Max();

        var hours = d.HourMinutes.Select((m, h) => new HourBar(
            Math.Min(m, 60) / 60 * ChartHeight,
            $"{h:00}:00  {Format(TimeSpan.FromMinutes(m))}")).ToList();

        var apps = shown.Select((a, i) =>
        {
            var share = d.Total.TotalMinutes > 0 ? $"{a.Time.TotalMinutes / d.Total.TotalMinutes * 100:0}% of the day" : "";
            var limit = a.LimitMinutes is { } m ? TimeSpan.FromMinutes(m) : (TimeSpan?)null;
            bool over = limit is { } l && a.Time > l;
            var detail = limit is not { } lim ? share
                : over ? $"{Format(a.Time - lim)} over the {Format(lim)} limit"
                : $"Limit {Format(lim)} · {share}";
            return new AppRow(a.Id, a.Name, detail, over, Format(a.Time), LoadIcon(a.IconFile), Mono(a.Name),
                a.Time.TotalMinutes / max, limit is { } x ? x.TotalMinutes / max : -1, limit != null,
                new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        var alerts = d.Alerts.Select((a, i) => new AlertRow(a.Title, a.Detail, a.Time.ToString("HH:mm"),
            new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList();

        string? compare = null;
        if (d.Average is { } avg && d.Total > TimeSpan.Zero)
        {
            var diff = d.Total - avg;
            compare = Math.Abs(diff.TotalMinutes) < 5 ? "About your 7-day average"
                : $"{Format(diff.Duration())} {(diff < TimeSpan.Zero ? "less" : "more")} than your 7-day average";
        }

        var title = _day == DateTime.Today ? "Today" : _day == DateTime.Today.AddDays(-1) ? "Yesterday" : _day.ToString("dddd");
        DataContext = new DayView(_day.ToString("dddd, d MMMM"), title, Format(d.Total), compare,
            hours, apps, apps.Count > 0, alerts, alerts.Count > 0,
            alerts.Count == 0 ? "" : alerts.Count == 1 ? "1 alert" : $"{alerts.Count} alerts", _day < DateTime.Today);
    }

    void Sample()
    {
        var cpu = _stats.Cpu();
        CpuValue.Text = $"{cpu * 100:0}%";
        CpuSpark.Push(cpu);

        var (used, total) = _stats.Memory();
        MemValue.Text = $"{used:0.0} GB";
        MemLabel.Text = $"Memory of {total:0} GB";
        MemSpark.Push(used / total);

        var gpu = _stats.Gpu();
        GpuValue.Text = gpu is { } g ? $"{g * 100:0}%" : "n/a";
        if (gpu is { } v) GpuSpark.Push(v);
    }

    Bitmap? LoadIcon(string? file)
    {
        if (file == null) return null;
        if (!_icons.TryGetValue(file, out var bmp))
        {
            try { bmp = new Bitmap(Path.Combine(Data.IconDir, file)); }
            catch (Exception e) when (e is IOException or ArgumentException) { bmp = null; } // missing/corrupt: show letters
            _icons[file] = bmp;
        }
        return bmp;
    }

    static string Mono(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var s = words.Length > 1 ? $"{words[0][0]}{words[1][0]}" : name.Length > 1 ? name[..2] : name;
        return s.Length > 1 ? char.ToUpperInvariant(s[0]) + s[1..] : s.ToUpperInvariant();
    }

    static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m" : "0m";

    AppRow? _limitRow;

    void OnLimitButton(object? sender, RoutedEventArgs e) => _limitRow = (sender as Control)?.DataContext as AppRow;

    void OnLimitPick(object? sender, RoutedEventArgs e)
    {
        if (_limitRow == null || sender is not MenuItem { Tag: string tag }) return;
        var minutes = int.Parse(tag);
        try { Data.SetLimit(_limitRow.Id, minutes == 0 ? null : minutes); }
        catch (Microsoft.Data.Sqlite.SqliteException) { return; } // agent busy writing: the limit simply isn't saved; the UI stays unchanged
        Load();
    }

    void OnPrev(object? sender, RoutedEventArgs e) { _day = _day.AddDays(-1); Load(); }
    void OnNext(object? sender, RoutedEventArgs e) { _day = _day.AddDays(1); Load(); }
    void OnToday(object? sender, RoutedEventArgs e) { _day = DateTime.Today; Load(); }

    void OnTheme(object? sender, RoutedEventArgs e)
    {
        App.SetTheme((string)((Button)sender!).Tag!);
        UpdateThemeButtons();
    }

    void UpdateThemeButtons()
    {
        ThemeSystem.Classes.Set("on", App.Theme == "system");
        ThemeLight.Classes.Set("on", App.Theme == "light");
        ThemeDark.Classes.Set("on", App.Theme == "dark");
    }

    protected override void OnClosed(EventArgs e)
    {
        _live.Stop();
        _refresh.Stop();
        _stats.Dispose();
        foreach (var b in _icons.Values) b?.Dispose();
        base.OnClosed(e);
    }
}
