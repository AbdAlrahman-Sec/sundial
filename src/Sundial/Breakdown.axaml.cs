using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Sundial.App;

public sealed record CatSlice(string Name, string Time, string Share, IBrush Color, double Minutes);
public sealed record SiteRow(string Name, string Detail, string Time, string Mono, IBrush Color, double Used, Thickness Separator);
public sealed record BreakdownView(List<CatSlice> Categories, bool HasCategories, List<SiteRow> Sites, bool HasSites);

public partial class Breakdown : UserControl
{
    // "See all websites": the window opens the Apps page on its Websites tab.
    public static event Action? SeeSites;

    public Breakdown() => InitializeComponent();

    public void Show(List<AppUsage> apps, List<SiteUsage> sites, int maxSites = 6)
    {
        var split = Categories.Split(apps, sites);
        var sum = split.Sum(c => c.Time.TotalMinutes);
        var cats = split.Select(c => new CatSlice(c.Name, Ui.Format(c.Time), $"{c.Time.TotalMinutes / sum * 100:0}%",
            Categories.ColorOf(c.Name), c.Time.TotalMinutes)).ToList();

        var browsing = Math.Max(apps.Where(a => a.IsBrowser).Sum(a => a.Time.TotalMinutes), sites.Sum(s => s.Time.TotalMinutes));
        var top = sites.Take(maxSites).ToList();
        var max = top.Select(s => s.Time.TotalMinutes).DefaultIfEmpty(1).Max();
        var rows = top.Select((s, i) => new SiteRow(s.Name, $"{s.Category} · {s.Time.TotalMinutes / browsing * 100:0}% of browsing",
            Ui.Format(s.Time), s.Name[..1].ToUpperInvariant(), Categories.ColorOf(s.Category), s.Time.TotalMinutes / max,
            new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList();

        // The split bar: one star column per category, with a hairline gap between.
        Bar.Children.Clear();
        Bar.ColumnDefinitions.Clear();
        for (int i = 0; i < cats.Count; i++)
        {
            Bar.ColumnDefinitions.Add(new ColumnDefinition(cats[i].Minutes, GridUnitType.Star));
            var part = new Border { Background = cats[i].Color, Margin = new Thickness(0, 0, i < cats.Count - 1 ? 2 : 0, 0) };
            ToolTip.SetTip(part, $"{cats[i].Name} · {cats[i].Time}");
            Grid.SetColumn(part, i);
            Bar.Children.Add(part);
        }

        DataContext = new BreakdownView(cats, cats.Count > 0, rows, rows.Count > 0);
    }

    void OnSeeSites(object? sender, RoutedEventArgs e) => SeeSites?.Invoke();
}
