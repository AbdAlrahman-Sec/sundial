using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Sundial.App;

public sealed record WeekDay(DateTime Date, string Name, string Time, double Height, string Tip, bool IsToday, bool IsPast, bool Dim);
public sealed record MiniBar(double Height, string Tip, bool Dim);
public sealed record WeekApp(string Name, string Detail, string Time, Bitmap? Icon, string Mono, List<MiniBar> Days, Thickness Separator);
public sealed record Fact(string Label, string Value, Thickness Separator);
public sealed record ReviewRow(string Title, string Detail, string Value, Thickness Separator);
public sealed record WeekView(string RangeLabel, string Title, string Total, string? Compare, Geometry? CompareArrow,
    List<WeekDay> Days, bool ShowAverage, Thickness AverageAt, string AverageLabel,
    List<WeekApp> Apps, bool HasApps, List<Fact> Facts, bool CanGoNext,
    List<ReviewRow> Changes, List<ReviewRow> FocusRows, bool HasReview, string ChangesTitle);

public partial class WeekPage : UserControl
{
    const double ChartHeight = 140; // pixels for the busiest day (at least 4 h)
    const double MiniHeight = 22;   // the per-app day bars

    DateTime _start = StartOf(DateTime.Today);

    // Clicking a day opens it on the Day page.
    public event Action<DateTime>? DayPicked;
    // "See all apps": asks the window to show a page.
    public event Action<string>? Open;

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
        bool current = _start == thisWeek;
        var d = Data.LoadRange(_start, 7);
        var prev = Data.LoadRange(_start.AddDays(-7), 7);

        var total = TimeSpan.FromMinutes(d.DayMinutes.Sum());
        var prevTotal = TimeSpan.FromMinutes(prev.DayMinutes.Sum());
        int daysSoFar = Math.Clamp((DateTime.Today - _start).Days + 1, 1, 7);
        // Average over the days with screen time: days before Sundial was installed, or spent away, would drag it down.
        var avg = total / Math.Max(1, d.DayMinutes.Count(m => m >= 1));

        // Scale in whole hours, at least 4, so short days don't look huge.
        var scaleHours = Math.Max(4, Math.Ceiling(d.DayMinutes.DefaultIfEmpty(0).Max() / 60));
        var days = d.DayMinutes.Select((m, i) =>
        {
            var date = _start.AddDays(i);
            var t = TimeSpan.FromMinutes(m);
            return new WeekDay(date, date.ToString("ddd"), date > DateTime.Today ? "" : Ui.Format(t),
                m / 60 / scaleHours * ChartHeight, $"{date:dddd, d MMMM}: {Ui.Format(t)}", date == DateTime.Today, date <= DateTime.Today,
                current && date != DateTime.Today);
        }).ToList();
        // The dashed average line, measured from the top of the bar area (ChartHeight + 12 px headroom).
        var avgY = 12 + ChartHeight - avg.TotalHours / scaleHours * ChartHeight;

        var top = d.Apps.Take(10).ToList();
        var miniMax = top.SelectMany(a => d.AppDays.GetValueOrDefault(a.Id) ?? []).DefaultIfEmpty(1).Max();
        var apps = top.Select((a, i) =>
        {
            var perDay = d.AppDays.GetValueOrDefault(a.Id) ?? new double[7];
            var used = perDay.Count(m => m >= 1);
            var share = total.TotalMinutes > 0 ? $"{a.Time.TotalMinutes / total.TotalMinutes * 100:0}% of the week" : "";
            var detail = used > 1 ? $"{share} · {Ui.Format(a.Time / used)} a day on {used} days" : share;
            var bars = perDay.Select((m, k) => new MiniBar(m <= 0 ? 0 : Math.Max(2, m / miniMax * MiniHeight),
                $"{_start.AddDays(k):dddd}: {Ui.Format(TimeSpan.FromMinutes(m))}", current && _start.AddDays(k) != DateTime.Today)).ToList();
            return new WeekApp(a.Name, detail, Ui.Format(a.Time), Ui.Icon(a.IconFile), Ui.Mono(a.Name), bars,
                new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        string? compare = null;
        string arrow = "";
        if (prevTotal > TimeSpan.Zero && total > TimeSpan.Zero)
        {
            // Compare like with like: the same number of days into last week.
            var prevSoFar = TimeSpan.FromMinutes(prev.DayMinutes.Take(daysSoFar).Sum());
            var diff = total - prevSoFar;
            bool same = Math.Abs(diff.TotalMinutes) < 15;
            compare = same ? "About the same as last week"
                : $"{Ui.Format(diff.Duration())} {(diff < TimeSpan.Zero ? "less" : "more")} than last week{(daysSoFar < 7 ? " by this day" : "")}";
            arrow = same ? "M1.5,5 H8.5" : diff < TimeSpan.Zero ? "M5,1.5 V8.5 M2,5.5 L5,8.5 L8,5.5" : "M5,8.5 V1.5 M2,4.5 L5,1.5 L8,4.5";
        }

        var facts = new List<(string, string)> { ("Daily average", Ui.Format(avg)) };
        if (total > TimeSpan.Zero)
        {
            int busiest = Array.IndexOf(d.DayMinutes, d.DayMinutes.Max());
            facts.Add(("Busiest day", $"{_start.AddDays(busiest):dddd} · {Ui.Format(TimeSpan.FromMinutes(d.DayMinutes[busiest]))}"));
        }
        facts.Add(("Apps used", d.Apps.Count.ToString()));
        facts.Add(("Last week", Ui.Format(prevTotal)));

        // The review: which apps moved most against last week (the same days so far), and how focused the week was.
        var prevApps = (daysSoFar < 7 ? Data.LoadRange(_start.AddDays(-7), daysSoFar).Apps : prev.Apps).ToDictionary(a => a.Id, a => a.Time);
        var changes = d.Apps.Select(a => (a.Name, Now: a.Time, Before: prevApps.GetValueOrDefault(a.Id)))
            .Concat(prev.Apps.Where(p => !d.Apps.Any(a => a.Id == p.Id)).Select(p => (p.Name, Now: TimeSpan.Zero, Before: prevApps.GetValueOrDefault(p.Id))))
            .Where(c => (c.Now - c.Before).Duration() >= TimeSpan.FromMinutes(15))
            .OrderByDescending(c => (c.Now - c.Before).Duration()).Take(4)
            .Select((c, i) => new ReviewRow(c.Name, $"{Ui.Format(c.Before)} → {Ui.Format(c.Now)}",
                $"{(c.Now >= c.Before ? "+" : "−")}{Ui.Format((c.Now - c.Before).Duration())}", new Thickness(0, i == 0 ? 0 : 0.5, 0, 0)))
            .ToList();
        var focus = Data.Focus(_start, _start.AddDays(7));
        var prevFocus = Data.Focus(_start.AddDays(-7), _start.AddDays(-7 + daysSoFar));
        var focusRows = new List<(string, string, string)>();
        if (focus.LongestApp != null)
            focusRows.Add(("Longest stretch", $"{focus.LongestApp} · {focus.LongestAt:dddd HH:mm}", Ui.Format(focus.Longest)));
        if (total >= TimeSpan.FromHours(1))
            focusRows.Add(("App switches", prevFocus.SwitchesPerHour > 0 ? $"{prevFocus.SwitchesPerHour:0} an hour the week before" : "Moving from one app to another",
                $"{focus.SwitchesPerHour:0} an hour"));
        if (focus.BestHour is { } h)
            focusRows.Add(("Calmest hour", "When you switch apps the least", $"{h:00}:00 – {(h + 1) % 24:00}:00"));
        // Goals: on how many of the week's days each was reached.
        var goals = Data.Goals();
        if (goals.Count > 0)
        {
            var history = Data.GoalHistory(goals, _start, daysSoFar);
            foreach (var g in goals)
                focusRows.Add(($"{g.Name} goal", $"At least {Ui.Short(g.Minutes)} a day",
                    $"{history[g.Id].Count(m => m >= g.Minutes)} of {daysSoFar} days"));
        }
        // Projects: the week's time on each, and on how many days.
        var projects = Data.Projects();
        if (projects.Count > 0)
        {
            var pd = Data.ProjectDays(projects, _start, daysSoFar);
            foreach (var p in projects.OrderByDescending(p => pd[p.Id].Sum()))
                if (pd[p.Id].Sum() >= 1)
                    focusRows.Add((p.Name, $"Project · worked on {pd[p.Id].Count(m => m >= 1)} of {daysSoFar} days", Ui.Format(TimeSpan.FromMinutes(pd[p.Id].Sum()))));
        }
        var focusList = focusRows.Select((f, i) => new ReviewRow(f.Item1, f.Item2, f.Item3, new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList();

        var end = _start.AddDays(6);
        var title = current ? "This week" : _start == thisWeek.AddDays(-7) ? "Last week" : $"Week of {_start:d MMMM}";
        var range = _start.Month == end.Month ? $"{_start:%d}–{end:d MMMM yyyy}" : $"{_start:d MMM} – {end:d MMM yyyy}";
        DataContext = new WeekView(range, title, Ui.Format(total), compare, arrow == "" ? null : Geometry.Parse(arrow),
            days, avg > TimeSpan.Zero, new Thickness(0, avgY, 0, 0), $"avg {Ui.Format(avg)}",
            apps, apps.Count > 0, facts.Select(f => new Fact(f.Item1, f.Item2, default)).ToList(), _start < thisWeek,
            changes, focusList, total >= TimeSpan.FromMinutes(30) && (changes.Count > 0 || focusList.Count > 0),
            daysSoFar < 7 ? "Changes against last week, same days" : "Changes against last week");
        WeekBreakdown.Show(d.Apps, d.Sites);
    }

    void OnDay(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is WeekDay d) DayPicked?.Invoke(d.Date);
    }

    void OnSeeApps(object? sender, RoutedEventArgs e) => Open?.Invoke("apps");

    void OnPrev(object? sender, RoutedEventArgs e) { _start = _start.AddDays(-7); Load(); }
    void OnNext(object? sender, RoutedEventArgs e) { _start = _start.AddDays(7); Load(); }
    void OnThis(object? sender, RoutedEventArgs e) { _start = StartOf(DateTime.Today); Load(); }
}
