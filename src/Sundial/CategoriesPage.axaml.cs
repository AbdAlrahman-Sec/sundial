using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Sundial.App;

public sealed record CategoryRow(string Name, IBrush Color, IBrush Tint, string Detail, bool IsOver, string Today, string Week,
    double Used, double LimitAt, int? Limit, bool IsCustom, Thickness Separator, bool Varies)
{
    public string EditTip => IsCustom ? "Rename or recolor" : "Change color";
}
public sealed record CategoriesView(string Subtitle, List<CategoryRow> Rows);

// Time per category, a daily limit for each, and the user's own categories.
public partial class CategoriesPage : UserControl
{
    // "Open Apps": asks the window to show a page.
    public event Action<string>? Open;

    public CategoriesPage()
    {
        InitializeComponent();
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
        var max = cats.Select(c => Math.Max(today.GetValueOrDefault(c.Name), limits.GetValueOrDefault(c.Name).Minutes)).DefaultIfEmpty(1).Max();
        if (max <= 0) max = 1;

        var rows = cats.Select((c, i) =>
        {
            var used = TimeSpan.FromMinutes(today.GetValueOrDefault(c.Name));
            int? limit = limits.TryGetValue(c.Name, out var l) ? l.Minutes : null;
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
                limit is { } x ? x / max : -1, limit, Categories.IsCustom(c.Name), new Thickness(0, i == 0 ? 0 : 0.5, 0, 0), l.Varies);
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

    void OnNew(object? sender, RoutedEventArgs e) => ShowEditor(NewButton, null);

    void OnEdit(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CategoryRow row } b) ShowEditor(b, row);
    }

    // One editor for a new category and an existing one: a name (built-in names stay), then any color:
    // quick swatches, a saturation/brightness square with a dot, a hue slider, and an exact hex value.
    void ShowEditor(Control anchor, CategoryRow? row)
    {
        bool builtin = row is { IsCustom: false };
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var name = new TextBox { Watermark = "Name, like Study or Work", MaxLength = 24, Text = row?.Name ?? "", IsEnabled = !builtin };
        AutomationProperties.SetName(name, "Category name");
        var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap };
        error.Bind(TextBlock.ForegroundProperty, error.GetResourceObservable("Alert"));

        var spectrum = new ColorSpectrum { Components = ColorSpectrumComponents.SaturationValue, Shape = ColorSpectrumShape.Box, Height = 150, CornerRadius = new CornerRadius(8) };
        var hue = new ColorSlider { ColorModel = ColorModel.Hsva, ColorComponent = ColorComponent.Component1, IsPerceptive = true, IsAlphaVisible = false, Height = 22, Margin = new Thickness(0, 2, 0, 0) };
        var hex = new TextBox { Width = 110, MaxLength = 7 };
        var preview = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14) };
        AutomationProperties.SetName(spectrum, "Saturation and brightness");
        AutomationProperties.SetName(hue, "Hue");
        AutomationProperties.SetName(hex, "Hex color");

        var swatches = new WrapPanel();
        HsvColor current = default;
        bool sync = false;
        // Every way of picking a color ends here, and keeps the others in step.
        void Pick(HsvColor c, object? from)
        {
            if (sync) return;
            sync = true;
            current = c;
            var rgb = c.ToRgb();
            if (from != spectrum) spectrum.HsvColor = c;
            if (from != hue) hue.HsvColor = c;
            if (from != hex) hex.Text = $"#{rgb.R:X2}{rgb.G:X2}{rgb.B:X2}";
            preview.Background = new ImmutableSolidColorBrush(rgb);
            foreach (var s in swatches.Children.OfType<Button>()) s.Classes.Set("on", Color.Parse((string)s.Tag!) == rgb);
            sync = false;
        }
        spectrum.ColorChanged += (_, e) => Pick(spectrum.HsvColor, spectrum);
        hue.ColorChanged += (_, e) => Pick(hue.HsvColor, hue);
        hex.TextChanged += (_, _) => { if (Color.TryParse(hex.Text?.Trim(), out var c) && hex.Text!.Trim().Length == 7) Pick(c.ToHsv(), hex); };

        // Quick picks: the suggested colors, then the built-in ones.
        foreach (var h in CategoryRules.Palette.Concat(CategoryRules.Builtin.Select(b => b.Color)).Distinct())
        {
            var s = new Button { Classes = { "swatch" }, Margin = new Thickness(0, 0, 6, 6), Tag = h, Content = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Categories.Brush(h) } };
            AutomationProperties.SetName(s, "Color " + h);
            s.Click += (_, _) => Pick(Color.Parse(h).ToHsv(), s);
            swatches.Children.Add(s);
        }

        void Save()
        {
            var n = builtin ? row!.Name : name.Text?.Trim() ?? "";
            var rgb = current.ToRgb();
            var color = $"#{rgb.R:X2}{rgb.G:X2}{rgb.B:X2}";
            string? problem = n.Length == 0 ? "Give it a name."
                : !builtin && !n.Equals(row?.Name, StringComparison.OrdinalIgnoreCase)
                  && (n.Equals(Categories.Hidden, StringComparison.OrdinalIgnoreCase) || Categories.All.Any(c => c.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
                    ? $"There is already a category called “{n}”." : null;
            if (problem == null)
                try
                {
                    if (row == null) Data.AddCategory(n, color);
                    else if (builtin) Data.SetBuiltinColor(n, color);
                    else Data.RenameCategory(row.Name, n, color);
                }
                catch (Microsoft.Data.Sqlite.SqliteException) { problem = "Couldn't save just now. Try again."; }
            error.Text = problem;
            error.IsVisible = problem != null;
            if (problem != null) return;
            flyout.Hide();
            Load();
        }

        var save = new Button { Classes = { "primary" }, Content = row == null ? "Create" : "Save" };
        var cancel = new Button { Classes = { "flat" }, Content = "Cancel" };
        save.Click += (_, _) => Save();
        cancel.Click += (_, _) => flyout.Hide();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } };
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), Children = { buttons } };
        Grid.SetColumn(buttons, 1);
        if (builtin && Categories.IsRecolored(row!.Name))
        {
            var reset = new Button { Classes = { "link" }, Content = "Default color", VerticalAlignment = VerticalAlignment.Center };
            reset.Click += (_, _) =>
            {
                try { Data.SetBuiltinColor(row.Name, null); } catch (Microsoft.Data.Sqlite.SqliteException) { return; }
                flyout.Hide();
                Load();
            };
            footer.Children.Add(reset);
        }

        var panel = new StackPanel
        {
            Width = 280, Spacing = 10,
            Children =
            {
                new TextBlock { Text = row == null ? "NEW CATEGORY" : builtin ? row.Name.ToUpperInvariant() : "EDIT CATEGORY", Classes = { "caption" } },
                name,
                new TextBlock { Text = "COLOR", Classes = { "caption" } }, swatches, spectrum, hue,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { preview, hex } },
                error, footer,
            },
        };
        if (builtin) panel.Children.Remove(name);
        panel.KeyDown += (_, e) => { if (e.Key == Key.Enter) Save(); };
        flyout.Content = panel;

        // A new category starts on the first suggested color no category uses yet.
        var start = row != null ? Categories.Hex(row.Color)
            : CategoryRules.Palette.FirstOrDefault(p => !Categories.All.Any(c => Categories.Hex(c.Color).Equals(p, StringComparison.OrdinalIgnoreCase))) ?? CategoryRules.Palette[0];
        Pick(Color.Parse(start).ToHsv(), null);
        if (!builtin) flyout.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        flyout.ShowAt(anchor);
    }
}
