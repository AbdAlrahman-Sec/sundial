using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Microsoft.Data.Sqlite;

namespace Sundial.App;

public sealed record GoalDot(IBrush? Fill, IBrush? Stroke, string Tip);
public sealed record GoalRow(long Id, string Name, IBrush Color, string Detail, double Used, string Pill, List<GoalDot> Week, string WeekText, Thickness Separator);
public sealed record GoalsView(string Subtitle, List<GoalRow> Goals, bool HasGoals, List<string> Targets);

// Daily goals: time to reach in a category or in focus sessions, with today's progress and the last 7 days.
public partial class GoalsPage : UserControl
{
    static readonly int[] Quick = [30, 60, 120, 180, 240, 360];
    int _minutes = 120;

    public GoalsPage() => InitializeComponent();

    public void Load()
    {
        var goals = Data.Goals();
        var from = DateTime.Today.AddDays(-6);
        var history = Data.GoalHistory(goals, from, 7);
        IBrush accent = Brush("Accent"), faint = Brush("Faint");

        var rows = goals.Select((g, i) =>
        {
            var days = history[g.Id];
            var today = days[^1];
            int hit = days.Count(m => m >= g.Minutes);
            var dots = days.Select((m, d) => new GoalDot(m >= g.Minutes ? accent : null, m >= g.Minutes ? accent : faint,
                $"{from.AddDays(d):dddd}: {Ui.Format(TimeSpan.FromMinutes(m))}")).ToList();
            var detail = today >= g.Minutes ? $"Reached · {Ui.Format(TimeSpan.FromMinutes(today))} today"
                : $"{Ui.Format(TimeSpan.FromMinutes(today))} of {Ui.Short(g.Minutes)} today";
            return new GoalRow(g.Id, g.Name, g.Kind == "focus" ? accent : Categories.ColorOf(g.Target), detail,
                Math.Clamp(today / g.Minutes, 0, 1), $"{Ui.Short(g.Minutes)} a day", dots, $"{hit} of the last 7 days", new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        int reached = goals.Count(g => history[g.Id][^1] >= g.Minutes);
        var subtitle = goals.Count == 0 ? "Time you want to reach each day" : $"{reached} of {goals.Count} reached today";
        var taken = goals.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = new[] { "Focus" }.Concat(Categories.All.Select(c => c.Name)).Where(t => !taken.Contains(t)).ToList();

        DataContext = new GoalsView(subtitle, rows, rows.Count > 0, targets);
        Target.SelectedIndex = targets.Count > 0 ? 0 : -1;
        foreach (var b in Amounts.Children.OfType<Button>()) b.Classes.Set("on", (string?)b.Tag == _minutes.ToString());
    }

    IBrush Brush(string key) => (this.TryFindResource(key, ActualThemeVariant, out var b) ? b as IBrush : null) ?? Brushes.Gray;

    void OnAmount(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string t } || !int.TryParse(t, out var m)) return;
        _minutes = m;
        foreach (var b in Amounts.Children.OfType<Button>()) b.Classes.Set("on", b == sender);
    }

    void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (Target.SelectedItem is not string target) return;
        Try(() => Data.AddGoal(target == "Focus" ? "focus" : "category", target == "Focus" ? "" : target, _minutes));
    }

    // The pill: pick a new daily amount.
    void OnMinutes(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: GoalRow row } button) return;
        var menu = new MenuFlyout();
        foreach (var q in Quick)
        {
            var item = new MenuItem { Header = $"{Ui.Short(q)} a day" };
            item.Click += (_, _) => Try(() => Data.SetGoal(row.Id, q));
            menu.Items.Add(item);
        }
        menu.ShowAt(button);
    }

    void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: GoalRow row }) Try(() => Data.DeleteGoal(row.Id));
    }

    void Try(Action write)
    {
        try { write(); }
        catch (SqliteException) { } // agent busy writing for over 5 s: nothing saved, the page shows what is stored
        Load();
    }
}
