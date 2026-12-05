using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Sundial.App;

public sealed record CategoryRow(string Name, IBrush Color, IBrush Tint, string Detail, bool IsOver, string Today, string Week,
    double Used, double LimitAt, int? Limit, bool IsCustom, Thickness Separator);
public sealed record CategoriesView(string Subtitle, List<CategoryRow> Rows);

// Time per category, a daily limit for each, and the user's own categories.
public partial class CategoriesPage : UserControl
{
    // "Open Apps": asks the window to show a page.
    public event Action<string>? Open;

    public CategoriesPage()
    {
        InitializeComponent();
        NewButton.Flyout = NewEditor();
    }

    public void Load()
    {
        var apps = Data.AllApps(); // also reads the user's own categories
        var sites = Data.AllSites().Where(s => s.Category != Categories.Hidden).ToList();
        var limits = Data.CategoryLimits();
        var today = CategoryRules.Split(apps.Select(a => (a.Category, a.Today.TotalMinutes, a.IsBrowser)), sites.Select(s => (s.Category, s.Today.TotalMinutes)));
        var week = CategoryRules.Split(apps.Select(a => (a.Category, a.Week.TotalMinutes, a.IsBrowser)), sites.Select(s => (s.Category, s.Week.TotalMinutes)));

        var cats = Categories.All.OrderByDescending(c => today.GetValueOrDefault(c.Name)).ThenByDescending(c => week.GetValueOrDefault(c.Name)).ToList();
        // One scale: the busiest category today, or the largest limit.
        var max = cats.Select(c => Math.Max(today.GetValueOrDefault(c.Name), limits.GetValueOrDefault(c.Name))).DefaultIfEmpty(1).Max();
        if (max <= 0) max = 1;

        var rows = cats.Select((c, i) =>
        {
            var used = TimeSpan.FromMinutes(today.GetValueOrDefault(c.Name));
            int? limit = limits.TryGetValue(c.Name, out var l) ? l : null;
            bool over = limit is { } m && used.TotalMinutes >= m;
            var members = apps.Where(a => a.Category == c.Name).Concat(sites.Where(s => s.Category == c.Name))
                .OrderByDescending(a => a.All).Select(a => a.Name).ToList();
            var who = members.Count switch
            {
                0 => "Nothing in it yet",
                1 => members[0],
                2 => $"{members[0]} and {members[1]}",
                _ => $"{members[0]}, {members[1]} and {members.Count - 2} more",
            };
            var detail = limit is not { } lim ? who
                : over ? $"{Ui.Format(used - TimeSpan.FromMinutes(lim))} over the {Ui.Short(lim)} limit"
                : $"{Ui.Format(TimeSpan.FromMinutes(lim) - used)} left today · {who}";
            return new CategoryRow(c.Name, c.Color, new ImmutableSolidColorBrush(((ISolidColorBrush)c.Color).Color, 0.16), detail, over,
                Dash(used), Dash(TimeSpan.FromMinutes(week.GetValueOrDefault(c.Name))), used.TotalMinutes / max,
                limit is { } x ? x / max : -1, limit, Categories.IsCustom(c.Name), new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        int custom = cats.Count(c => Categories.IsCustom(c.Name));
        var subtitle = $"{cats.Count} categories" + (custom > 0 ? $" · {custom} of your own" : "") + (limits.Count > 0 ? $" · {limits.Count} with a daily limit" : "");
        DataContext = new CategoriesView(subtitle, rows);
    }

    static string Dash(TimeSpan t) => t <= TimeSpan.Zero ? "–" : Ui.Format(t);

    void OnOpenApps(object? sender, RoutedEventArgs e) => Open?.Invoke("apps");

    // Deleting asks first: its apps and websites go back to their usual category.
    void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CategoryRow row } b) return;
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var delete = new Button { Classes = { "primary" }, Content = "Delete" };
        var cancel = new Button { Classes = { "flat" }, Content = "Cancel" };
        delete.Click += (_, _) =>
        {
            try { Data.DeleteCategory(row.Name); }
            catch (Microsoft.Data.Sqlite.SqliteException) { return; } // agent busy writing: try again
            flyout.Hide();
            Load();
        };
        cancel.Click += (_, _) => flyout.Hide();
        flyout.Content = new StackPanel
        {
            Width = 260, Spacing = 10,
            Children =
            {
                new TextBlock { Text = $"Delete “{row.Name}”?", FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "Its apps and websites go back to their usual category, and its limit is removed.", TextWrapping = TextWrapping.Wrap, Classes = { "muted" } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, delete } },
            },
        };
        flyout.ShowAt(b);
    }

    // The new-category editor: a name and a color.
    Flyout NewEditor()
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var name = new TextBox { Watermark = "Name, like Study or Work", MaxLength = 24 };
        AutomationProperties.SetName(name, "Category name");
        var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap };
        error.Bind(TextBlock.ForegroundProperty, error.GetResourceObservable("Alert"));
        string color = CategoryRules.Palette[0];
        var swatches = new WrapPanel();
        foreach (var hex in CategoryRules.Palette)
        {
            var s = new Button { Classes = { "swatch" }, Margin = new Thickness(0, 0, 6, 6), Tag = hex, Content = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Categories.Brush(hex) } };
            AutomationProperties.SetName(s, "Color " + hex);
            s.Click += (_, _) => { color = hex; Mark(); };
            swatches.Children.Add(s);
        }
        void Mark() { foreach (var c in swatches.Children.OfType<Button>()) c.Classes.Set("on", (string?)c.Tag == color); }

        void Create()
        {
            var n = name.Text?.Trim() ?? "";
            string? problem = n.Length == 0 ? "Give it a name."
                : n.Equals(Categories.Hidden, StringComparison.OrdinalIgnoreCase) || Categories.All.Any(c => c.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
                    ? $"There is already a category called “{n}”." : null;
            if (problem == null)
                try { Data.AddCategory(n, color); }
                catch (Microsoft.Data.Sqlite.SqliteException) { problem = "Couldn't save just now. Try again."; }
            error.Text = problem;
            error.IsVisible = problem != null;
            if (problem != null) return;
            flyout.Hide();
            Load();
        }

        var create = new Button { Classes = { "primary" }, Content = "Create" };
        var cancel = new Button { Classes = { "flat" }, Content = "Cancel" };
        create.Click += (_, _) => Create();
        cancel.Click += (_, _) => flyout.Hide();
        var panel = new StackPanel
        {
            Width = 260, Spacing = 10,
            Children =
            {
                new TextBlock { Text = "NEW CATEGORY", Classes = { "caption" } }, name,
                new TextBlock { Text = "COLOR", Classes = { "caption" } }, swatches, error,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, create } },
            },
        };
        panel.KeyDown += (_, e) => { if (e.Key == Key.Enter) Create(); };
        flyout.Content = panel;
        flyout.Opening += (_, _) =>
        {
            name.Text = "";
            error.IsVisible = false;
            // The first color no category uses yet.
            color = CategoryRules.Palette.FirstOrDefault(p => !Categories.All.Any(c => ((ISolidColorBrush)c.Color).Color == Color.Parse(p))) ?? CategoryRules.Palette[0];
            Mark();
        };
        flyout.Opened += (_, _) => name.Focus();
        return flyout;
    }
}
