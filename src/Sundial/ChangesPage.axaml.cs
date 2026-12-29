using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Sundial.App;

public sealed record SuspectRow(string Name, string Why, Geometry Icon);
public sealed record SuspectGroup(string Label, List<SuspectRow> Rows);
public sealed record ShiftCard(Shift Shift, string Title, string Levels, string Way, List<SuspectGroup> Suspects);
public sealed record EffectRow(string Label, string Before, string After, string Way, bool Worse, bool Same);
public sealed record EffectsView(List<EffectRow> Rows);
public sealed record ChangeDay(DateTime Day, string Label, ObservableCollection<ChangeRow> Items);
public sealed record ChangesView(string Caption, string Headline, string Note, List<ShiftCard> Shifts, bool HasTimeline = false, bool IsEmpty = false)
{
    public bool HasReasons => Shifts.Any(s => s.Suspects.Count > 0);
}

// One entry of the timeline. Opened in place, so the rest of the list stays as it is.
public sealed class ChangeRow(Change c, Thickness separator) : INotifyPropertyChanged
{
    public Change Change => c;
    public Thickness Separator => separator;
    public string What { get; } = ChangesPage.What(c);
    public string Time { get; } = c.DayOnly ? "" : c.At.ToString("HH:mm");
    public Geometry Icon { get; } = Ui.KindIcon(c.Kind);
    public bool IsWarning => c.Kind is "crash" or "stop";
    public string Spoken => string.Join(", ", new[] { c.Name, c.Detail, What, $"{c.At:d MMMM}", Time, IsOpen ? "open" : "" }.Where(s => s != ""));

    public EffectsView? Opened { get; private set; }
    public bool IsOpen => Opened != null;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Open(EffectsView? effects) { Opened = effects; PropertyChanged?.Invoke(this, new(null)); }
}

// The days this PC's usual levels moved, what may be behind it, and everything that changed. Read when the page opens and let go when it is left; nothing runs in the background for it.
public partial class ChangesPage : UserControl
{
    const int Step = 30; // timeline rows built at a time

    static readonly (string Label, string[] Kinds)[] Groups =
        [("Programs", ["install", "update", "remove", "startup"]), ("Windows and drivers", ["windows", "driver"]), ("Crashes", ["crash", "stop"])];

    bool _loading;
    string? _group; // null: all
    ChangeReport? _report;
    List<Change> _timeline = [], _picked = [];
    ObservableCollection<ChangeDay> _days = [];
    int _built;

    public ChangesPage() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != IsVisibleProperty || IsVisible) return;
        bool read = _report != null;
        Clear();
        if (read) GiveBack();
    }

    // What reading took, about 15 MB, is given back once the next page is on screen.
    static void GiveBack() => Dispatcher.UIThread.Post(() => GC.Collect(2, GCCollectionMode.Aggressive), DispatcherPriority.ContextIdle);

    void Clear()
    {
        DataContext = Timeline.ItemsSource = null;
        Filters.Children.Clear();
        (_report, _timeline, _picked, _days) = (null, [], [], []);
    }

    public async void Load()
    {
        if (_report == null) DataContext = new ChangesView("READING", $"Looking back over {Shifts.History} days", "Sundial's own history, and the records Windows keeps.", []);
        if (_loading) return; // left and opened again: the read that is still running fills it
        _loading = true;
        try
        {
            var report = await Task.Run(() => Shifts.Report(DateTime.Today));
            if (IsVisible) Show(report);
            else GiveBack(); // left while it was reading
        }
        catch (Exception x) // async void: an escaped exception would close the app
        {
            Clear();
            DataContext = new ChangesView("NOT READ", "The changes couldn't be read", $"{x.Message} Open the page again to try once more.", []);
        }
        finally { _loading = false; }
    }

    void Show(ChangeReport r)
    {
        (_report, _timeline) = (r, Changes.Fold(r.Timeline));
        var (title, note) = Shifts.Verdict(r);
        DataContext = new ChangesView(r.Days.Count switch { 0 => "NOTHING RECORDED YET", 1 => "1 DAY RECORDED", var n => $"{n} DAYS RECORDED" },
            title, note, r.Shifts.Select(s => Card(s, r.Shifts.Count == 1)).ToList(), r.Timeline.Count > 0, r.Timeline.Count == 0);

        // Filters: All, then only what exists.
        Filters.Children.Clear();
        Filters.Children.Add(Filter("All", null, _timeline.Count));
        foreach (var (label, kinds) in Groups)
            if (_timeline.Count(c => kinds.Contains(c.Kind)) is > 0 and var n) Filters.Children.Add(Filter(label, label, n));
        Pick(Filters.Children.Any(b => (string?)b.Tag == _group) ? _group : null);
    }

    // alone: the headline above has said what moved and when, so the card only says what the chart shows.
    static ShiftCard Card(Shift s, bool alone)
    {
        SuspectRow Row(Suspect x) => new(x.Name, x.Why, Ui.KindIcon(x.Change?.Kind ?? s.Metric switch { "processor" => "cpu", "gputemp" or "cputemp" => "temp", var m => m }));
        SuspectGroup[] groups = [new("LIKELY", s.Suspects.Where(x => x.Likely).Select(Row).ToList()),
            new("ONLY HAPPENED AROUND THE SAME TIME", s.Suspects.Where(x => !x.Likely).Select(Row).ToList())];
        return new(s with { Points = s.Points.OrderBy(p => p.Day).ToList() }, alone ? Shifts.Label(s) : s.Title, alone ? "" : $"{Ui.DayName(s.Day)} · {Shifts.Move(s)}",
            s.Worse ? "Worse" : "Better", groups.Where(g => g.Rows.Count > 0).ToList());
    }

    public static string Value(double v, string unit) => unit switch { "celsius" => $"{v:0}°C", "count" => $"{v:0.#}", _ => $"{v:0}%" };

    public static string What(Change c) => c.Kind switch
    {
        "install" => "Installed", "update" => Shifts.Unsure(c) ? "Changed" : "Updated", "remove" => "Removed", "windows" => "Installed", "driver" => "New driver", "startup" => "Startup",
        "crash" => c.Count switch { 1 => "Crashed", 2 => "Crashed twice", var n => $"Crashed {n} times" }, _ => "", // a stop's name says it all
    };

    Button Filter(string label, string? group, int count)
    {
        var b = new Button
        {
            Classes = { "pill" }, Tag = group,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { new TextBlock { Text = label }, new TextBlock { Text = count.ToString(), Opacity = 0.55 } },
            },
        };
        AutomationProperties.SetName(b, $"{label}, {count}");
        b.Click += (_, _) => Pick(group);
        return b;
    }

    void Pick(string? group)
    {
        _group = group;
        foreach (var b in Filters.Children)
        {
            b.Classes.Set("on", (string?)b.Tag == group);
            AutomationProperties.SetItemStatus(b, (string?)b.Tag == group ? "Selected" : "");
        }
        var kinds = Groups.FirstOrDefault(g => g.Label == group).Kinds;
        _picked = kinds == null ? _timeline : _timeline.Where(c => kinds.Contains(c.Kind)).ToList();
        _built = 0;
        Timeline.ItemsSource = _days = [];
        More();
    }

    // The next rows, added under the ones already there.
    void More()
    {
        foreach (var c in _picked.Skip(_built).Take(Step))
        {
            if (_days.Count == 0 || _days[^1].Day != c.At.Date) _days.Add(new(c.At.Date, Ui.DayName(c.At.Date), []));
            var items = _days[^1].Items;
            items.Add(new(c, new Thickness(0, items.Count == 0 ? 0 : 0.5, 0, 0)));
        }
        _built += Step;
        Earlier.IsVisible = _built < _picked.Count;
    }

    void OnEarlier(object? sender, RoutedEventArgs e)
    {
        bool byKey = Earlier.Classes.Contains(":focus-visible");
        int first = _built;
        More();
        if (!byKey) return;
        UpdateLayout(); // on to the first new row: the button is below them all now, or gone
        Timeline.GetVisualDescendants().OfType<Button>().ElementAtOrDefault(first)?.Focus(NavigationMethod.Tab);
    }

    void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (_report is not { } r || (sender as Control)?.DataContext is not ChangeRow row) return;
        row.Open(row.IsOpen ? null : new(Shifts.Around(row.Change, r.Days, r.Timeline).Select(x => new EffectRow(x.Label, Value(x.Before, x.Unit), Value(x.After, x.Unit),
            x.Worse switch { true => "Worse", false => "Better", null => "No clear change" }, x.Worse == true, x.Worse == null)).ToList()));
    }
}

// A level that moved: each day's value, the usual level on either side as a step, and the day it moved. Gaps where a day wasn't recorded.
public sealed class ShiftLine : Control
{
    public static readonly StyledProperty<Shift?> ShiftProperty = AvaloniaProperty.Register<ShiftLine, Shift?>(nameof(Shift));
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<ShiftLine, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<IBrush?> LineProperty = AvaloniaProperty.Register<ShiftLine, IBrush?>(nameof(Line));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<ShiftLine, IBrush?>(nameof(Track));

    static ShiftLine() => AffectsRender<ShiftLine>(ShiftProperty, StrokeProperty, LineProperty, TrackProperty, TextElement.ForegroundProperty);

    public Shift? Shift { get => GetValue(ShiftProperty); set => SetValue(ShiftProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); } // the usual levels
    public IBrush? Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); } // the days
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    const double Side = 44, Foot = 22; // room for the level on either side, and for the days underneath
    int? _hover; // a day, counted from the first

    double Cell => (Bounds.Width - 2 * Side) / ((Shift!.Points[^1].Day - Shift.Points[0].Day).Days + 1); // each day's width

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (Shift is not { Points.Count: > 0 }) return;
        int day = (int)Math.Floor((e.GetPosition(this).X - Side) / Cell);
        if (day != _hover) { _hover = day; InvalidateVisual(); }
    }

    protected override void OnPointerExited(PointerEventArgs e) { _hover = null; InvalidateVisual(); }

    // The values the chart runs between: a small move keeps looking small.
    public static (double Low, double High) Range(Shift s)
    {
        double low = Math.Min(Math.Min(s.Before, s.After), s.Points.Min(p => p.Value)), high = Math.Max(Math.Max(s.Before, s.After), s.Points.Max(p => p.Value));
        double more = Math.Max(0, (s.Unit == "count" ? 3 : 20) - (high - low)) / 2;
        low = s.Unit == "count" ? 0 : Math.Max(0, low - more);
        return (low, Math.Max(high + more, low + 1));
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // hover anywhere on the chart
        double w = Bounds.Width, floor = Bounds.Height - Foot;
        if (Shift is not { Points: { Count: > 0 } points } s || w <= 2 * Side) return;
        var (low, high) = Range(s);
        var first = points[0].Day;
        double cell = Cell;
        double X(DateTime d) => Side + ((d - first).Days + 0.5) * cell;
        double Y(double v) => 6 + (high - v) / (high - low) * (floor - 14);
        var ink = TextElement.GetForeground(this);
        FormattedText Text(string t, IBrush? brush, FontWeight weight) =>
            new(t, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(TextElement.GetFontFamily(this), weight: weight), 12, brush);

        ctx.DrawLine(new Pen(Track, 1), new Point(Side, floor - 0.5), new Point(w - Side, floor - 0.5));

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            for (int i = 0; i < points.Count; i++)
            {
                var p = new Point(X(points[i].Day), Y(points[i].Value));
                if (i > 0 && points[i].Day - points[i - 1].Day == TimeSpan.FromDays(1)) { g.LineTo(p); continue; }
                if (i > 0) g.EndFigure(false);
                g.BeginFigure(p, false);
            }
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(Line, 1, lineJoin: PenLineJoin.Round), geo);
        foreach (var (day, value) in points) ctx.DrawEllipse(Line, null, new Point(X(day), Y(value)), 1.75, 1.75); // a day with gaps on both sides shows too

        // The usual level as a step, on the edge between the last day before and the first day since.
        double edge = X(s.Day) - cell / 2, before = Math.Round(Y(s.Before)), after = Math.Round(Y(s.After));
        ctx.DrawLine(new Pen(Line, 1, DashStyle.Dash), new Point(edge, 0), new Point(edge, floor));
        var step = new Pen(Stroke, 2, lineCap: PenLineCap.Round);
        ctx.DrawLine(step, new Point(Side, before), new Point(edge, before));
        ctx.DrawLine(step, new Point(edge, after), new Point(w - Side, after));
        var was = Text(ChangesPage.Value(s.Before, s.Unit), ink, FontWeight.SemiBold);
        var now = Text(ChangesPage.Value(s.After, s.Unit), ink, FontWeight.SemiBold);
        ctx.DrawText(was, new Point(0, before - was.Height / 2));
        ctx.DrawText(now, new Point(w - now.Width, after - now.Height / 2));

        // Underneath: the day under the pointer and its value, else where the chart starts and ends and the day it moved.
        void Under(FormattedText t, double x) => ctx.DrawText(t, new Point(Math.Clamp(x - t.Width / 2, Side, w - Side - t.Width), floor + 5));
        if (points.FindIndex(p => (p.Day - first).Days == _hover) is >= 0 and var n)
        {
            var at = new Point(X(points[n].Day), Y(points[n].Value));
            ctx.DrawLine(new Pen(Line, 0.5), new Point(at.X, 0), new Point(at.X, floor));
            ctx.DrawEllipse(ink, null, at, 3.5, 3.5);
            Under(Text($"{points[n].Day:ddd d MMM} · {ChangesPage.Value(points[n].Value, s.Unit)}", ink, FontWeight.SemiBold), at.X);
            return;
        }
        var moved = Text($"{s.Day:d MMM}", ink, FontWeight.SemiBold);
        var from = Text($"{first:d MMM}", Line, FontWeight.Normal);
        var to = Text(points[^1].Day == DateTime.Today ? "Today" : $"{points[^1].Day:d MMM}", Line, FontWeight.Normal);
        Under(moved, edge);
        if (edge - moved.Width / 2 > Side + from.Width + 12) Under(from, Side);
        if (edge + moved.Width / 2 < w - Side - to.Width - 12) Under(to, w - Side);
    }
}
