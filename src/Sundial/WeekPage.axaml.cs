using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace Sundial.App;

public sealed record WeekDay(DateTime Date, string Name, string Time, double Height, string Tip, bool IsToday, bool IsPast);
public sealed record WeekApp(string Name, string Detail, string Time, Bitmap? Icon, string Mono, double Used, Thickness Separator);
public sealed record Fact(string Label, string Value, Thickness Separator);
public sealed record WeekView(string RangeLabel, string Title, string Total, string? Compare, string ScaleLabel,
    List<WeekDay> Days, List<WeekApp> Apps, bool HasApps, List<Fact> Facts, bool CanGoNext);

public partial class WeekPage : UserControl
{
    const double ChartHeight = 140; // pixels for the busiest day (at least 4 h)

    DateTime _start = StartOf(DateTime.Today);

    // Clicking a day opens it on the Day page.
    public event Action<DateTime>? DayPicked;

    public WeekPage() => InitializeComponent();

    static DateTime StartOf(DateTime day)
    {
        int back = ((int)day.DayOfWeek - (int)Ui.FirstDayOfWeek() + 7) % 7;
        return day.Date.AddDays(-back);
    }

    public void Load()
    {
        var thisWeek = StartOf(DateTime.Today);
        if (_start > thisWeek) _start = thisWeek;
        var d = Data.LoadRange(_start, 7);
        var prev = Data.LoadRange(_start.AddDays(-7), 7);

        var total = TimeSpan.FromMinutes(d.DayMinutes.Sum());
        var prevTotal = TimeSpan.FromMinutes(prev.DayMinutes.Sum());
        // Average over the days that have passed (a week in progress isn't divided by 7).
        int daysSoFar = Math.Clamp((DateTime.Today - _start).Days + 1, 1, 7);
        var avg = total / daysSoFar;

        // Scale in whole hours, at least 4, so short days don't look huge.
        var scaleHours = Math.Max(4, Math.Ceiling(d.DayMinutes.DefaultIfEmpty(0).Max() / 60));
        var days = d.DayMinutes.Select((m, i) =>
        {
            var date = _start.AddDays(i);
            var t = TimeSpan.FromMinutes(m);
            return new WeekDay(date, date.ToString("ddd"), date > DateTime.Today ? "" : Ui.Format(t),
                m / 60 / scaleHours * ChartHeight, $"{date:dddd, d MMMM}: {Ui.Format(t)}", date == DateTime.Today, date <= DateTime.Today);
        }).ToList();

        var top = d.Apps.Take(10).ToList();
        var max = top.Select(a => a.Time.TotalMinutes).DefaultIfEmpty(1).Max();
        var apps = top.Select((a, i) => new WeekApp(a.Name,
            total.TotalMinutes > 0 ? $"{a.Time.TotalMinutes / total.TotalMinutes * 100:0}% of the week" : "",
            Ui.Format(a.Time), Ui.Icon(a.IconFile), Ui.Mono(a.Name), a.Time.TotalMinutes / max,
            new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList();

        string? compare = null;
        if (prevTotal > TimeSpan.Zero && total > TimeSpan.Zero)
        {
            // Compare like with like: the same number of days into last week.
            var prevSoFar = TimeSpan.FromMinutes(prev.DayMinutes.Take(daysSoFar).Sum());
            var diff = total - prevSoFar;
            compare = Math.Abs(diff.TotalMinutes) < 15 ? "About the same as last week"
                : $"{Ui.Format(diff.Duration())} {(diff < TimeSpan.Zero ? "less" : "more")} than last week{(daysSoFar < 7 ? " by this day" : "")}";
        }

        var facts = new List<(string, string)> { ("Daily average", Ui.Format(avg)) };
        if (total > TimeSpan.Zero)
        {
            int busiest = Array.IndexOf(d.DayMinutes, d.DayMinutes.Max());
            facts.Add(("Busiest day", $"{_start.AddDays(busiest):dddd} · {Ui.Format(TimeSpan.FromMinutes(d.DayMinutes[busiest]))}"));
        }
        facts.Add(("Apps used", d.Apps.Count.ToString()));
        if (d.Apps.Count > 0) facts.Add(("Top app", d.Apps[0].Name));
        facts.Add(("Last week", Ui.Format(prevTotal)));

        var end = _start.AddDays(6);
        var title = _start == thisWeek ? "This week" : _start == thisWeek.AddDays(-7) ? "Last week" : $"Week of {_start:d MMMM}";
        var range = _start.Month == end.Month ? $"{_start:d}–{end:d MMMM yyyy}" : $"{_start:d MMM} – {end:d MMM yyyy}";
        DataContext = new WeekView(range, title, Ui.Format(total), compare, $"{scaleHours:0}h", days, apps, apps.Count > 0,
            facts.Select((f, i) => new Fact(f.Item1, f.Item2, new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList(),
            _start < thisWeek);
    }

    void OnDay(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is WeekDay d) DayPicked?.Invoke(d.Date);
    }

    void OnPrev(object? sender, RoutedEventArgs e) { _start = _start.AddDays(-7); Load(); }
    void OnNext(object? sender, RoutedEventArgs e) { _start = _start.AddDays(7); Load(); }
    void OnThis(object? sender, RoutedEventArgs e) { _start = StartOf(DateTime.Today); Load(); }
}
