using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Sundial.App;

public sealed record AlertEntry(string Title, string Detail, string Time, Geometry Icon, bool IsWarning, Thickness Separator);
public sealed record AlertDay(string Label, List<AlertEntry> Items);
public sealed record AlertsView(string Subtitle, List<AlertDay> Days, bool HasAlerts);

// Every notification Sundial has sent, newest first, grouped by day.
public partial class AlertsPage : UserControl
{
    string? _kind;

    public AlertsPage() => InitializeComponent();

    public void Load()
    {
        var all = Data.AlertHistory(_kind);
        var days = all.GroupBy(a => a.Time.Date).Select(g => new AlertDay(Ui.DayName(g.Key),
            g.Select((a, i) => new AlertEntry(a.Title, a.Detail, a.Time.ToString("HH:mm"), Ui.KindIcon(a.Kind),
                a.Kind is "cpu" or "memory", new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList())).ToList();

        var label = _kind == null ? "" : " " + Ui.Kinds.First(k => k.Kind == _kind).Label.ToLowerInvariant();
        var subtitle = all.Count == 0 ? "Nothing yet" : all.Count == 1 ? $"1{label} alert" : $"{all.Count}{label} alerts";
        if (all.Count == 500) subtitle = $"Latest 500{label} alerts";
        DataContext = new AlertsView(subtitle, days, all.Count > 0);
    }

    void OnFilter(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button b) return;
        _kind = b.Tag as string;
        foreach (var c in Filters.Children) c.Classes.Set("on", c == b);
        Load();
    }
}
