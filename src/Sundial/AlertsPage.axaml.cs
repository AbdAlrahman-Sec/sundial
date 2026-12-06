using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Sundial.App;

public sealed record AlertEntry(string Title, string Detail, string Time, Geometry Icon, bool IsWarning, string Page, string Action, Thickness Separator);
public sealed record AlertDay(string Label, List<AlertEntry> Items);
public sealed record AlertsView(string Subtitle, string Today, string Week, string Often, string OftenDetail,
    List<AlertDay> Days, bool HasAlerts, bool ShowFilters, string EmptyTitle, string EmptyText);

// Every notification Sundial has sent, newest first, grouped by day.
public partial class AlertsPage : UserControl
{
    string? _kind;

    // Asks the window to show a page: where the setting behind an alert lives.
    public event Action<string>? Open;

    public AlertsPage() => InitializeComponent();

    public void Load()
    {
        if (Manage.IsVisible) Manage.Load();
        var all = Data.AlertHistory(null);
        var now = DateTime.Now;
        var week = all.Where(a => a.Time >= DateTime.Today.AddDays(-6)).ToList();
        var top = week.GroupBy(a => a.Kind).OrderByDescending(g => g.Count()).FirstOrDefault();

        // Filters: All, then only the kinds that have alerts (and the one picked, so it can be unpicked).
        var counts = all.GroupBy(a => a.Kind).ToDictionary(g => g.Key, g => g.Count());
        if (_kind != null && !counts.ContainsKey(_kind)) _kind = null;
        Filters.Children.Clear();
        Filters.Children.Add(Filter("All", null, all.Count));
        foreach (var (kind, label) in Ui.Kinds)
            if (counts.TryGetValue(kind, out var n)) Filters.Children.Add(Filter(label, kind, n));

        var shown = _kind == null ? all : all.Where(a => a.Kind == _kind).ToList();
        var days = shown.GroupBy(a => a.Time.Date).Select(g => new AlertDay(Ui.DayName(g.Key),
            g.Select((a, i) =>
            {
                var (page, action) = a.Kind == "limit" && a.Title.EndsWith(" is blocked for today") ? ("blocks", "Blocks")
                    : a.Kind == "focus" ? ("focus", "Focus")
                    : a.Kind == "goal" ? ("goals", "Goals")
                    : a.Kind is "limit" or "rule" ? ("limits", "Limits") : ("manage", "Manage");
                var mins = (now - a.Time).TotalMinutes;
                var time = mins < 1 ? "Just now" : mins < 60 ? $"{(int)mins} min ago" : a.Time.ToString("HH:mm");
                return new AlertEntry(a.Title, a.Detail, time, Ui.KindIcon(a.Kind), a.Kind is "cpu" or "diskio" or "memory" or "leak" or "temp" or "disk" or "startup" or "remote" or "protection",
                    page, action, new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
            }).ToList())).ToList();

        int today = all.Count(a => a.Time >= DateTime.Today);
        var subtitle = all.Count == 0 ? "Nothing yet" : all.Count == 500 ? "Latest 500 alerts" : all.Count == 1 ? "1 alert" : $"{all.Count} alerts";
        DataContext = new AlertsView(subtitle, today.ToString(), week.Count.ToString(),
            top == null ? "–" : Ui.Kinds.FirstOrDefault(k => k.Kind == top.Key).Label ?? top.Key,
            top == null ? "Nothing this week" : $"{top.Count()} of {week.Count} this week",
            days, shown.Count > 0, all.Count > 0,
            _kind == null ? "No alerts" : $"No {Ui.Kinds.First(k => k.Kind == _kind).Label.ToLowerInvariant()} alerts",
            "When an app reaches its limit or something unusual happens, it shows up here.");
    }

    Button Filter(string label, string? kind, int count)
    {
        var b = new Button
        {
            Classes = { "pill" }, Tag = kind,
            Content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6,
                Children = { new TextBlock { Text = label }, new TextBlock { Text = count.ToString(), Opacity = 0.55 } },
            },
        };
        Avalonia.Automation.AutomationProperties.SetName(b, label);
        b.Classes.Set("on", kind == _kind);
        b.Click += (_, _) => { _kind = kind; Load(); };
        return b;
    }

    void OnOpen(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not AlertEntry a) return;
        if (a.Page == "manage") Show(manage: true);
        else Open?.Invoke(a.Page);
    }

    void OnView(object? sender, RoutedEventArgs e) => Show(manage: sender == ViewManage);

    void Show(bool manage)
    {
        Manage.IsVisible = manage;
        HistoryView.IsVisible = !manage;
        ViewManage.Classes.Set("on", manage);
        ViewHistory.Classes.Set("on", !manage);
        Load();
    }
}
