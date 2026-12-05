using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;

namespace Sundial.App;

public sealed record AppsRow(long Id, string Name, string Detail, bool IsOver, string Today, string Open, string Week, string All,
    Bitmap? Icon, string Mono, int? Limit, double Used, double LimitAt, Thickness Separator,
    string Category, IBrush CatColor, string CatKey, bool CanLimit, IBrush? TileBrush, IBrush? MonoBrush);
public sealed record AppsView(string Title, string Subtitle, List<AppsRow> Apps, bool HasApps, List<AppsRow> Idle, string IdleTitle, bool HasIdle,
    string Empty, bool ShowEmpty, List<Fact> Facts, bool ShowFacts, List<AppsRow> Hidden, bool HasHidden);

// Every app (or website) Sundial has seen, so a limit or category can be set even on one not used today.
public partial class AppsPage : UserControl
{
    List<AppTotal> _all = [];
    TimeSpan _browsingToday; // all browser time today, for the Websites summary
    string _sort = "today"; // today, open, week, all or name
    bool _sites;

    public AppsPage()
    {
        InitializeComponent();
        MarkSort();
        ShowSites(false);
    }

    public void Load()
    {
        _all = _sites ? Data.AllSites() : Data.AllApps();
        if (_sites) _browsingToday = Data.AllApps().Where(a => a.IsBrowser).Aggregate(TimeSpan.Zero, (t, a) => t + a.Today);
        Show();
    }

    public void ShowSites(bool sites)
    {
        if (_sites != sites) Search.Text = "";
        _sites = sites;
        ModeApps.Classes.Set("on", !sites);
        ModeSites.Classes.Set("on", sites);
        Search.Watermark = sites ? "Search websites" : "Search apps";
        NameCaption.Text = sites ? "WEBSITE" : "APP";
        SortOpen.IsVisible = !sites; // websites have no open time
        if (sites && _sort == "open") { _sort = "today"; MarkSort(); }
    }

    void OnMode(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode }) return;
        ShowSites(mode == "sites");
        Load();
    }

    // The category pill: a menu of the categories, saved at once.
    void OnCategory(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AppsRow row } b) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (name, color) in Categories.All)
        {
            var item = new MenuItem
            {
                Header = name,
                Icon = new Ellipse { Width = 8, Height = 8, Fill = color },
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = name == row.Category,
            };
            item.Click += (_, _) => { Data.SetCategory(row.CatKey, name); Load(); };
            menu.Items.Add(item);
        }
        if (_sites)
        {
            // Names come from window titles, so some won't be real sites: hiding one gives its time back to the browser.
            bool hidden = row.Category == Categories.Hidden;
            var hide = new MenuItem { Header = hidden ? "Show again" : "Not a website – hide it" };
            hide.Click += (_, _) => { if (hidden) Data.ClearCategory(row.CatKey); else Data.SetCategory(row.CatKey, Categories.Hidden); Load(); };
            menu.Items.Add(new Separator());
            menu.Items.Add(hide);
        }
        menu.ShowAt(b);
    }

    void OnSearch(object? sender, TextChangedEventArgs e) => Show();

    void OnSort(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string sort }) return;
        _sort = sort;
        MarkSort();
        Show();
    }

    // The column the list is sorted by reads in the accent color, with a small arrow.
    void MarkSort()
    {
        foreach (var b in new[] { SortName, SortToday, SortOpen, SortWeek, SortAll }) b.Classes.Set("on", (string?)b.Tag == _sort);
        Classes.Set("by-today", _sort == "today");
        Classes.Set("by-week", _sort == "week");
        Classes.Set("by-all", _sort == "all");
        Classes.Set("by-open", _sort == "open");
    }

    TimeSpan Period(AppTotal a) => _sort switch { "week" => a.Week, "all" => a.All, "open" => a.OpenToday, _ => a.Today };

    void Show()
    {
        var q = Search.Text?.Trim() ?? "";
        var found = _all.Where(a => q.Length == 0 || a.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        var hiddenSites = found.Where(a => a.Category == Categories.Hidden).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        found.RemoveAll(a => a.Category == Categories.Hidden);

        List<AppTotal> used, idle;
        if (_sort == "name")
        {
            used = found.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
            idle = [];
        }
        else
        {
            // Any time at all counts as used: a few seconds in Burp is still Burp used today.
            used = found.Where(a => Period(a) > TimeSpan.Zero).OrderByDescending(Period).ToList();
            // Running in the background today first (tray apps never brought to the front), then by when last used.
            idle = found.Where(a => Period(a) <= TimeSpan.Zero).OrderByDescending(a => a.OpenToday > TimeSpan.Zero).ThenByDescending(a => a.LastUsed).ToList();
        }
        // One scale per list: the busiest app in the chosen period (or all time, sorted by name), limits included.
        var max = used.Select(a => Math.Max((_sort == "name" ? a.All : Period(a)).TotalMinutes, _sort == "today" ? a.LimitMinutes ?? 0 : 0))
            .DefaultIfEmpty(1).Max();

        AppsRow Row(AppTotal a, int i)
        {
            var limit = a.LimitMinutes is { } m ? TimeSpan.FromMinutes(m) : (TimeSpan?)null;
            bool over = limit is { } l && a.Today > l;
            var last = a.LastUsed.Year >= 2000 ? $"{(_sites ? "Visited" : "Last used")} {Ui.Ago(a.LastUsed)}"
                : _sites ? "Never visited" : a.OpenToday > TimeSpan.Zero ? "Running in the background" : "Never used";
            var detail = limit is not { } lim ? last
                : over ? $"{Ui.Format(a.Today - lim)} over the {Ui.Format(lim)} limit"
                : $"Limit {Ui.Format(lim)} · {last}";
            var value = (_sort == "name" ? a.All : Period(a)).TotalMinutes;
            return new AppsRow(a.Id, a.Name, detail, over, Dash(a.Today), Dash(a.OpenToday), Dash(a.Week), Dash(a.All),
                Ui.Icon(a.IconFile), _sites ? a.Name[..1].ToUpperInvariant() : Ui.Mono(a.Name), a.LimitMinutes, value / max,
                _sort == "today" && limit is { } x ? x.TotalMinutes / max : -1, new Thickness(0, i == 0 ? 0 : 0.5, 0, 0),
                a.Category, Categories.ColorOf(a.Category), a.Key, !_sites,
                _sites ? Tint(Categories.ColorOf(a.Category)) : Resource("Fill"), _sites ? Categories.ColorOf(a.Category) : Resource("Muted"));
        }

        int limited = _all.Count(a => a.LimitMinutes != null);
        int hiddenCount = _all.Count(a => a.Category == Categories.Hidden);
        var subtitle = _sites ? $"{_all.Count - hiddenCount} tracked" + (hiddenCount > 0 ? $" · {hiddenCount} hidden" : "")
            : $"{_all.Count} tracked" + (limited > 0 ? $" · {limited} with a daily limit" : "");
        var empty = _all.Count == 0 ? (_sites ? "No websites yet. Sundial names them from your browser's window title." : "Nothing tracked yet.")
            : q.Length > 0 ? $"No {(_sites ? "website" : "app")} matches “{q}”." : "Nothing used in this period.";
        var verb = _sites ? "visited" : "used";
        var idleTitle = _sort switch { "week" => $"Not {verb} in the last 7 days", "all" => $"Never {verb}", "open" => "Not open today", _ => $"Not {verb} today" };
        DataContext = new AppsView(_sites ? "Websites" : "Apps", subtitle, used.Select(Row).ToList(), used.Count > 0, idle.Select(Row).ToList(), idleTitle, idle.Count > 0,
            empty, used.Count == 0, _sites ? Summary() : [], _sites && _all.Count > 0, hiddenSites.Select(Row).ToList(), hiddenSites.Count > 0);
    }

    // Today's browsing at a glance, above the Websites list.
    List<Fact> Summary()
    {
        var today = _all.Where(a => a.Category != Categories.Hidden && a.Today > TimeSpan.Zero).OrderByDescending(a => a.Today).ToList();
        var onSites = today.Aggregate(TimeSpan.Zero, (t, a) => t + a.Today);
        var browsing = _browsingToday > onSites ? _browsingToday : onSites;
        var facts = new List<(string, string)>
        {
            ("Browsing today", Dash(browsing)),
            ("On named websites", browsing > TimeSpan.Zero ? $"{Dash(onSites)} · {onSites / browsing * 100:0}%" : "–"),
            ("Websites today", today.Count.ToString()),
            ("Top website", today.FirstOrDefault() is { } top ? $"{top.Name} · {Dash(top.Today)}" : "–"),
        };
        return facts.Select((f, i) => new Fact(f.Item1, f.Item2, new Thickness(i == 0 ? 0 : 0.5, 0, 0, 0))).ToList();
    }

    static IBrush Tint(IBrush b) => new ImmutableSolidColorBrush(((ISolidColorBrush)b).Color, 0.16);

    IBrush? Resource(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) ? v as IBrush : null;

    static string Dash(TimeSpan t) => t <= TimeSpan.Zero ? "–" : t < TimeSpan.FromMinutes(1) ? "<1m" : Ui.Format(t);
}
