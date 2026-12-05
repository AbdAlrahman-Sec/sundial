using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Sundial.App;

public sealed record HourBar(double Height, string Tip);
public sealed record AppRow(string Name, string Detail, string Time, Bitmap? Icon, string Mono, double Fraction, Thickness Separator);
public sealed record DayView(string DateLabel, string Title, string Total, string? Compare, List<HourBar> Hours, List<AppRow> Apps, bool HasApps, bool CanGoNext);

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
        var max = d.Apps.Count > 0 ? d.Apps[0].Time.TotalMinutes : 1;

        var hours = d.HourMinutes.Select((m, h) => new HourBar(
            Math.Min(m, 60) / 60 * ChartHeight,
            $"{h:00}:00  {Format(TimeSpan.FromMinutes(m))}")).ToList();

        var apps = d.Apps.Take(8).Select((a, i) => new AppRow(
            a.Name,
            d.Total.TotalMinutes > 0 ? $"{a.Time.TotalMinutes / d.Total.TotalMinutes * 100:0}% of the day" : "",
            Format(a.Time),
            LoadIcon(a.IconFile),
            Mono(a.Name),
            a.Time.TotalMinutes / max,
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
            hours, apps, apps.Count > 0, _day < DateTime.Today);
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
