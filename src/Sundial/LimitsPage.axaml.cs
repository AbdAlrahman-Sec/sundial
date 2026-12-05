using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Microsoft.Data.Sqlite;

namespace Sundial.App;

public sealed record LimitRow(long Id, string Name, string Detail, bool IsOver, bool HasLimit, double Used, double Limit,
    int? Minutes, Bitmap? Icon, string Mono, Thickness Separator);
public sealed record BlockedRow(long Id, string Name, string Detail, bool Paused, Bitmap? Icon, string Mono, Thickness Separator);
public sealed record LimitsView(string Subtitle, List<LimitRow> Limits, bool HasApps, string? MoreText, List<BlockedRow> Blocked, bool HasBlocked);

// Everything the user sets up to be told about: daily app limits and their own alerts.
public partial class LimitsPage : UserControl
{
    const int Shown = 8; // apps listed before "Show all"

    static readonly (string Kind, string Title, int[] Values, int Default, Func<int, string> Label, Func<int, string> Detail)[] Kinds =
    [
        ("screen", "Daily screen time", [60, 120, 180, 240, 300, 360, 480], 240, Ui.Short,
            v => $"Once a day, when today's screen time passes {Ui.Short(v)}."),
        ("break", "Break reminder", [30, 45, 60, 90, 120], 60, v => $"Every {Ui.Short(v)}",
            v => $"After {Ui.Short(v)} at the PC without a break, and again until you take one."),
        ("cpu", "High CPU", [50, 70, 80, 90], 80, v => $"{v}%",
            v => $"When the processor stays above {v}% for 5 minutes."),
        ("ram", "High memory", [70, 80, 90], 90, v => $"{v}%",
            v => $"When memory use stays above {v}% for 5 minutes."),
    ];

    sealed record AlertRow(string Kind, int Default, Func<int, string> Label, Func<int, string> Detail,
        TextBlock DetailText, Button Value, ToggleSwitch Switch)
    {
        public RuleItem? Rule { get; set; }
    }

    readonly List<AlertRow> _alerts = [];
    bool _all, _loading;

    public LimitsPage()
    {
        InitializeComponent();
        foreach (var (kind, title, values, def, label, detail) in Kinds)
        {
            var detailText = new TextBlock { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
            var value = new Button { Classes = { "value" } };
            Avalonia.Automation.AutomationProperties.SetName(value, title + " value");
            var sw = new ToggleSwitch { VerticalAlignment = VerticalAlignment.Center };
            Avalonia.Automation.AutomationProperties.SetName(sw, title);
            var row = new AlertRow(kind, def, label, detail, detailText, value, sw);

            var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            foreach (var v in values)
            {
                var item = new MenuItem { Header = label(v) };
                item.Click += (_, _) => Try(() => { if (row.Rule is { } r) Data.SetRuleValue(r.Id, v); else Data.AddRule(kind, v); });
                menu.Items.Add(item);
            }
            value.Flyout = menu;
            sw.IsCheckedChanged += (_, _) =>
            {
                if (_loading) return;
                bool on = sw.IsChecked == true;
                Try(() => { if (row.Rule is { } r) Data.SetRuleEnabled(r.Id, on); else if (on) Data.AddRule(kind, def); });
            };

            var grid = new Grid { ColumnDefinitions = new("32,12,*,16,Auto,16,Auto") };
            var tile = new Border { Width = 32, Height = 32, CornerRadius = new(8), Child = KindIcon(kind) };
            tile.Bind(Border.BackgroundProperty, tile.GetResourceObservable("Fill"));
            grid.Children.Add(tile);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title, FontWeight = FontWeight.Medium }, detailText } };
            Grid.SetColumn(text, 2); Grid.SetColumn(value, 4); Grid.SetColumn(sw, 6);
            grid.Children.AddRange([text, value, sw]);
            var border = new Border { Padding = new(0, 10), Child = grid, BorderThickness = new(0, _alerts.Count == 0 ? 0 : 0.5, 0, 0) };
            border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Sep"));
            AlertRows.Children.Add(border);
            _alerts.Add(row);
        }
    }

    public void Load()
    {
        var apps = Data.AllApps();
        // Apps with a limit first, then the most used this week (then all time).
        var ordered = apps.OrderByDescending(a => a.LimitMinutes != null).ThenByDescending(a => a.Week).ThenByDescending(a => a.All).ToList();
        int limited = ordered.Count(a => a.LimitMinutes != null);
        var shown = _all ? ordered : ordered.Take(Math.Max(Shown, limited)).ToList();
        var rows = shown.Select((a, i) =>
        {
            var min = TimeSpan.FromMinutes(1);
            var usage = a.Today >= min ? $"{Ui.Format(a.Today)} today · {Ui.Format(a.Week)} this week"
                      : a.Week >= min ? $"{Ui.Format(a.Week)} this week"
                      : $"Last used {Ui.Ago(a.LastUsed)}";
            if (a.LimitMinutes is not { } m)
                return new LimitRow(a.Id, a.Name, usage, false, false, 0, 0, null,
                    Ui.Icon(a.IconFile), Ui.Mono(a.Name), Sep(i));
            var lim = TimeSpan.FromMinutes(m);
            var scale = Math.Max(lim.TotalMinutes, a.Today.TotalMinutes);
            bool over = a.Today > lim;
            var detail = over ? $"{Ui.Format(a.Today - lim)} over today" : $"{Ui.Format(a.Today)} today · {Ui.Format(lim - a.Today)} left";
            return new LimitRow(a.Id, a.Name, detail, over, true, a.Today.TotalMinutes / scale, lim.TotalMinutes / scale, m,
                Ui.Icon(a.IconFile), Ui.Mono(a.Name), Sep(i));
        }).ToList();
        // Blocked now: time's up and blocking is on; also the ones on a break from it, to block again.
        var blocking = Data.Blocking();
        var nowUtc = DateTime.UtcNow;
        var blocked = apps.Where(a => blocking.ContainsKey(a.Id) && a.LimitMinutes is { } bm && a.Today >= TimeSpan.FromMinutes(bm))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select((a, i) =>
            {
                bool paused = blocking[a.Id] > nowUtc;
                var detail = paused ? $"Unblocked until {blocking[a.Id].ToLocalTime():HH:mm}"
                    : $"Blocked for today · {Ui.Format(a.Today)} of {Ui.Format(TimeSpan.FromMinutes(a.LimitMinutes!.Value))}";
                return new BlockedRow(a.Id, a.Name, detail, paused, Ui.Icon(a.IconFile), Ui.Mono(a.Name), Sep(i));
            }).ToList();

        string? more = _all ? (ordered.Count > Shown ? "Show fewer" : null)
                     : ordered.Count > shown.Count ? $"Show all {ordered.Count} apps" : null;

        // shortcut: one row per kind; extra rules of a kind made by the old "Add alert" menu stay in the database, unshown.
        var rules = Data.Rules();
        _loading = true;
        foreach (var row in _alerts)
        {
            row.Rule = rules.Where(r => r.Kind == row.Kind).OrderByDescending(r => r.Enabled).FirstOrDefault();
            int v = row.Rule?.Value ?? row.Default;
            bool on = row.Rule?.Enabled == true;
            row.DetailText.Text = row.Detail(v);
            row.Value.Content = LimitButton.Pill(row.Label(v));
            row.Value.Classes.Set("on", on);
            row.Switch.IsChecked = on;
        }
        _loading = false;

        int alertsOn = _alerts.Count(r => r.Rule?.Enabled == true);
        var subtitle = (limited, alertsOn) switch
        {
            (0, 0) => "Nothing set up yet",
            _ => $"{limited} app limit{(limited == 1 ? "" : "s")} · {alertsOn} alert{(alertsOn == 1 ? "" : "s")} on",
        };
        DataContext = new LimitsView(subtitle, rows, rows.Count > 0, more, blocked, blocked.Count > 0);
    }

    static Thickness Sep(int i) => new(0, i == 0 ? 0 : 0.5, 0, 0);

    void OnMoreTime(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => UnblockFor(sender, r => DateTime.UtcNow.AddMinutes(15));
    void OnUnblockToday(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => UnblockFor(sender, r => DateTime.Today.AddDays(1).ToUniversalTime());
    void OnBlockAgain(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => UnblockFor(sender, r => null);

    void UnblockFor(object? sender, Func<BlockedRow, DateTime?> until)
    {
        if (sender is Button { DataContext: BlockedRow row }) Try(() => Data.Unblock(row.Id, until(row)));
    }

    void OnMore(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _all = !_all;
        Load();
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
