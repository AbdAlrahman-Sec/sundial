using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Data.Sqlite;

namespace Sundial.App;

public sealed record ProjectBar(double Height, string Tip);
public sealed record ProjectRow(Project Project, string Name, string Keywords, List<ProjectBar> Days, string Today, string Week, Thickness Separator);
public sealed record ProjectsView(string Subtitle, List<ProjectRow> Projects, bool HasProjects);

// Projects: time grouped by what it was for, from keywords in window titles, app names and websites.
public partial class ProjectsPage : UserControl
{
    public ProjectsPage() => InitializeComponent();

    public void Load()
    {
        var projects = Data.Projects();
        var from = DateTime.Today.AddDays(-6);
        var days = Data.ProjectDays(projects, from, 7);
        double busiest = Math.Max(1, days.Values.SelectMany(d => d).DefaultIfEmpty().Max());

        var rows = projects.Select((p, i) =>
        {
            var d = days[p.Id];
            var bars = d.Select((m, k) => new ProjectBar(m / busiest * 28, $"{from.AddDays(k):dddd}: {Ui.Format(TimeSpan.FromMinutes(m))}")).ToList();
            return new ProjectRow(p, p.Name, p.Keywords, bars, Dash(d[^1]), Dash(d.Sum()), new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        var today = projects.Sum(p => days[p.Id][^1]);
        var subtitle = projects.Count == 0 ? "Time grouped by what it was for" : today > 0 ? $"{Ui.Format(TimeSpan.FromMinutes(today))} on projects today" : "Nothing on projects today";
        DataContext = new ProjectsView(subtitle, rows, rows.Count > 0);
    }

    static string Dash(double minutes) => minutes < 1 ? "–" : Ui.Format(TimeSpan.FromMinutes(minutes));

    void OnAdd(object? sender, RoutedEventArgs e)
    {
        var name = NewName.Text?.Trim() ?? "";
        if (name == "") { Show("Give the project a name."); return; }
        try { Data.AddProject(name, NewKeywords.Text ?? ""); }
        catch (SqliteException x) when (x.SqliteExtendedErrorCode == 2067) { Show($"There's already a project called “{name}”."); return; } // UNIQUE
        catch (SqliteException) { Show("Sundial is busy saving. Try again in a moment."); return; }
        NewName.Text = NewKeywords.Text = "";
        Show(null);
        Load();
    }

    void Show(string? problem)
    {
        Problem.Text = problem;
        Problem.IsVisible = problem != null;
    }

    // Change the keywords in a small editor under the button.
    void OnKeywords(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProjectRow row } button) return;
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var box = new TextBox { Text = row.Keywords, Watermark = "Keywords, separated by commas" };
        AutomationProperties.SetName(box, "Keywords");
        var save = new Button { Classes = { "primary" }, Content = "Save" };
        var cancel = new Button { Classes = { "flat" }, Content = "Cancel" };
        void Save()
        {
            try { Data.SetProjectKeywords(row.Project, box.Text ?? ""); }
            catch (SqliteException) { return; } // agent busy writing: try again
            flyout.Hide();
            Load();
        }
        save.Click += (_, _) => Save();
        box.KeyDown += (_, k) => { if (k.Key == Key.Enter) Save(); };
        cancel.Click += (_, _) => flyout.Hide();
        flyout.Content = new StackPanel
        {
            Width = 300, Spacing = 10,
            Children =
            {
                new TextBlock { Text = $"Keywords for {row.Name}", FontWeight = FontWeight.SemiBold },
                box,
                new TextBlock { Text = "Matched in window titles, app names and websites. Earlier time stays where it was counted.", TextWrapping = TextWrapping.Wrap, Classes = { "muted" } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } },
            },
        };
        flyout.Opened += (_, _) => box.Focus();
        flyout.ShowAt(button);
    }

    // Removing asks first: its counted time goes too.
    void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProjectRow row } button) return;
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var remove = new Button { Classes = { "primary" }, Content = "Remove" };
        var cancel = new Button { Classes = { "flat" }, Content = "Cancel" };
        remove.Click += (_, _) =>
        {
            try { Data.DeleteProject(row.Project.Id); }
            catch (SqliteException) { return; } // agent busy writing: try again
            flyout.Hide();
            Load();
        };
        cancel.Click += (_, _) => flyout.Hide();
        flyout.Content = new StackPanel
        {
            Width = 260, Spacing = 10,
            Children =
            {
                new TextBlock { Text = $"Remove “{row.Name}”?", FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "The time counted toward it is removed too. Your app and website time stays.", TextWrapping = TextWrapping.Wrap, Classes = { "muted" } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, remove } },
            },
        };
        flyout.ShowAt(button);
    }
}
