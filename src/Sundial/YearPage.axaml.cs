using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace Sundial.App;

public sealed record YearApp(string Name, string Detail, string Time, Bitmap? Icon, string Mono, double Share, Thickness Separator);
public sealed record YearView(string Subtitle, string Title, List<Fact> Facts, List<YearApp> Apps, bool HasApps, bool CanGoNext);

// A whole year: one square per day, the year's totals, and the apps that took it.
public partial class YearPage : UserControl
{
    int _year = DateTime.Today.Year;

    public event Action<DateTime>? DayPicked;

    public YearPage()
    {
        InitializeComponent();
        Map.DayPicked += d => DayPicked?.Invoke(d);
    }

    public void Load()
    {
        if (_year > DateTime.Today.Year) _year = DateTime.Today.Year;
        var first = new DateTime(_year, 1, 1);
        int days = DateTime.IsLeapYear(_year) ? 366 : 365;
        var d = Data.LoadRange(first, days);
        Map.Show(first, d.DayMinutes, Ui.FirstDayOfWeek());

        var total = TimeSpan.FromMinutes(d.DayMinutes.Sum());
        int tracked = d.DayMinutes.Count(m => m >= 1);
        var facts = new List<(string, string)>
        {
            ("Screen time", Ui.Format(total)),
            ("Daily average", tracked > 0 ? Ui.Format(total / tracked) : "–"),
            ("Days tracked", tracked.ToString()),
            ("Longest streak", tracked > 0 ? (Streak(d.DayMinutes) is var st && st == 1 ? "1 day" : $"{st} days") : "–"),
        };
        if (tracked > 0)
        {
            int busiest = Array.IndexOf(d.DayMinutes, d.DayMinutes.Max());
            facts.Insert(2, ("Busiest day", $"{first.AddDays(busiest):d MMM} · {Ui.Format(TimeSpan.FromMinutes(d.DayMinutes[busiest]))}"));
        }

        var top = d.Apps.Take(10).ToList();
        var max = top.Select(a => a.Time.TotalMinutes).DefaultIfEmpty(1).Max();
        var apps = top.Select((a, i) =>
        {
            int used = d.AppDays.GetValueOrDefault(a.Id)?.Count(m => m >= 1) ?? 0;
            var share = total.TotalMinutes > 0 ? $"{a.Time.TotalMinutes / total.TotalMinutes * 100:0}% of the year" : "";
            return new YearApp(a.Name, used > 1 ? $"{share} · on {used} days" : share, Ui.Format(a.Time), Ui.Icon(a.IconFile), Ui.Mono(a.Name),
                a.Time.TotalMinutes / max, new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        DataContext = new YearView(_year == DateTime.Today.Year ? "This year" : "Year", _year.ToString(),
            facts.Select((f, i) => new Fact(f.Item1, f.Item2, new Thickness(i == 0 ? 0 : 0.5, 0, 0, 0))).ToList(),
            apps, apps.Count > 0, _year < DateTime.Today.Year);
    }

    // Most days in a row with any screen time.
    public static int Streak(double[] minutes)
    {
        int best = 0, run = 0;
        foreach (var m in minutes) { run = m >= 1 ? run + 1 : 0; best = Math.Max(best, run); }
        return best;
    }

    void OnPrev(object? sender, RoutedEventArgs e) { _year--; Load(); }
    void OnNext(object? sender, RoutedEventArgs e) { _year++; Load(); }
    void OnThis(object? sender, RoutedEventArgs e) { _year = DateTime.Today.Year; Load(); }
}
