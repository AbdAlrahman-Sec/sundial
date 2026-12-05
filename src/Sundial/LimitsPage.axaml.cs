using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Microsoft.Data.Sqlite;

namespace Sundial.App;

public sealed record LimitRow(long Id, string Name, string Detail, bool IsOver, double Used, double Limit, string LimitText,
    int? Minutes, Bitmap? Icon, string Mono, Thickness Separator);
public sealed record RuleRow(long Id, string Title, string Detail, Geometry Icon, bool Enabled, Thickness Separator);
public sealed record LimitsView(string Subtitle, List<LimitRow> Limits, bool HasLimits, List<RuleRow> Rules, bool HasRules);

// Everything the user sets up to be told about: daily app limits and their own alert rules.
public partial class LimitsPage : UserControl
{
    static readonly int[] LimitChoices = [15, 30, 45, 60, 90, 120, 180, 240, 360];
    static readonly (string Kind, string Menu, int[] Values, Func<int, string> Label)[] RuleChoices =
    [
        ("screen", "Screen time today over", [120, 180, 240, 300, 360, 480], Ui.Short),
        ("break", "Break reminder every", [30, 45, 60, 90, 120], Ui.Short),
        ("cpu", "CPU above", [50, 70, 80, 90], v => $"{v}%"),
        ("ram", "Memory above", [70, 80, 90], v => $"{v}%"),
    ];

    public LimitsPage()
    {
        InitializeComponent();
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var (kind, label, values, fmt) in RuleChoices)
        {
            var parent = new MenuItem { Header = label, Icon = KindIcon(kind) };
            foreach (var v in values)
            {
                var item = new MenuItem { Header = fmt(v) };
                item.Click += (_, _) => Try(() => Data.AddRule(kind, v));
                parent.Items.Add(item);
            }
            menu.Items.Add(parent);
        }
        AddAlert.Flyout = menu;

        AddLimit.Flyout = _add;
    }

    // Refilled on each load, but never while open (the page reloads every 30 s). An empty menu would not open at all.
    readonly MenuFlyout _add = new() { Placement = PlacementMode.BottomEdgeAlignedRight };

    List<AppTotal> _apps = [];

    // "Add limit": apps without one, most used this week first (then all time), as App ▸ time.
    void FillAddLimit(MenuFlyout menu)
    {
        menu.Items.Clear();
        var free = _apps.Where(a => a.LimitMinutes == null).ToList();
        foreach (var a in free.OrderByDescending(a => a.Week).ThenByDescending(a => a.All).Take(15))
        {
            var parent = new MenuItem { Header = a.Name, Icon = Ui.Icon(a.IconFile) is { } bmp ? new Image { Source = bmp, Width = 16, Height = 16 } : null };
            foreach (var m in LimitChoices)
            {
                var item = new MenuItem { Header = Ui.Short(m) };
                item.Click += (_, _) => Try(() => Data.SetLimit(a.Id, m));
                parent.Items.Add(item);
            }
            menu.Items.Add(parent);
        }
        if (free.Count == 0) menu.Items.Add(new MenuItem { Header = "Every tracked app has a limit", IsEnabled = false });
        else if (free.Count > 15) menu.Items.Add(new MenuItem { Header = "More apps on the Apps page", IsEnabled = false });
    }

    public void Load()
    {
        var apps = _apps = Data.AllApps();
        if (!_add.IsOpen) FillAddLimit(_add);
        var limited = apps.Where(a => a.LimitMinutes != null).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var rows = limited.Select((a, i) =>
        {
            var lim = TimeSpan.FromMinutes(a.LimitMinutes!.Value);
            var scale = Math.Max(lim.TotalMinutes, a.Today.TotalMinutes);
            bool over = a.Today > lim;
            var detail = over ? $"{Ui.Format(a.Today - lim)} over today" : $"{Ui.Format(a.Today)} used today · {Ui.Format(lim - a.Today)} left";
            return new LimitRow(a.Id, a.Name, detail, over, a.Today.TotalMinutes / scale, lim.TotalMinutes / scale,
                $"{Ui.Short(a.LimitMinutes.Value)} a day", a.LimitMinutes, Ui.Icon(a.IconFile), Ui.Mono(a.Name),
                new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();


        var rules = Data.Rules().Select((r, i) =>
        {
            var (title, detail) = Ui.RuleText(r.Kind, r.Value);
            return new RuleRow(r.Id, title, detail, Ui.KindIcon(r.Kind), r.Enabled, new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        int on = rules.Count(r => r.Enabled);
        var subtitle = (rows.Count, on) switch
        {
            (0, 0) => "Nothing set up yet",
            _ => $"{rows.Count} app limit{(rows.Count == 1 ? "" : "s")} · {on} custom alert{(on == 1 ? "" : "s")} on",
        };
        DataContext = new LimitsView(subtitle, rows, rows.Count > 0, rules, rules.Count > 0);
    }

    void OnRuleToggle(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch { DataContext: RuleRow r } sw && sw.IsChecked != r.Enabled)
            Try(() => Data.SetRuleEnabled(r.Id, sw.IsChecked == true));
    }

    void OnRuleDelete(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is RuleRow r) Try(() => Data.DeleteRule(r.Id));
    }

    void Try(Action write)
    {
        try { write(); }
        catch (SqliteException) { } // agent busy writing for over 5 s: nothing saved, the page shows what is stored
        Load();
    }

    static Avalonia.Controls.Shapes.Path KindIcon(string kind) => new()
    {
        Data = Ui.KindIcon(kind), Classes = { "kind" }, StrokeThickness = 1.3, Width = 16, Height = 16,
        StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
    };
}
