using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;

namespace Sundial.App;

// A year of screen time, one square per day: weeks as columns, days of the week as rows, darker for more time.
// Hover shows the day; click opens it.
public sealed class YearMap : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<YearMap, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> EmptyProperty = AvaloniaProperty.Register<YearMap, IBrush?>(nameof(Empty));
    public static readonly StyledProperty<IBrush?> LabelProperty = AvaloniaProperty.Register<YearMap, IBrush?>(nameof(Label));

    static YearMap() => AffectsRender<YearMap>(FillProperty, EmptyProperty, LabelProperty);

    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? Empty { get => GetValue(EmptyProperty); set => SetValue(EmptyProperty, value); }
    public IBrush? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    public event Action<DateTime>? DayPicked;

    const double Left = 30, Top = 18, Gap = 3;
    DateTime _first;          // 1 January
    double[] _minutes = [];   // one per day of the year
    DayOfWeek _weekStart = DayOfWeek.Monday;
    int? _hover;

    public void Show(DateTime first, double[] minutes, DayOfWeek weekStart)
    {
        (_first, _minutes, _weekStart) = (first, minutes, weekStart);
        InvalidateVisual();
    }

    // Levels: none, under 1 h, 1-3 h, 3-5 h, 5 h and more.
    public static int Level(double minutes) => minutes < 1 ? 0 : minutes < 60 ? 1 : minutes < 180 ? 2 : minutes < 300 ? 3 : 4;

    int Row(DateTime d) => ((int)d.DayOfWeek - (int)_weekStart + 7) % 7;
    int Column(int day) => (Row(_first) + day) / 7;
    double Cell => Math.Max(6, (Bounds.Width - Left) / 54 - Gap);

    Rect RectOf(int day) => new(Left + Column(day) * (Cell + Gap), Top + Row(_first.AddDays(day)) * (Cell + Gap), Cell, Cell);

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) ? 800 : available.Width;
        double cell = Math.Max(6, (w - Left) / 54 - Gap);
        return new Size(w, Top + 7 * (cell + Gap) + 22);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        int? hit = null;
        for (int i = 0; i < _minutes.Length; i++)
            if (RectOf(i).Inflate(Gap / 2).Contains(p)) { hit = i; break; }
        if (hit != _hover) { _hover = hit; InvalidateVisual(); }
        Cursor = hit is { } h && _first.AddDays(h) <= DateTime.Today ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
    }

    protected override void OnPointerExited(PointerEventArgs e) { _hover = null; InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_hover is { } h && _first.AddDays(h) <= DateTime.Today) DayPicked?.Invoke(_first.AddDays(h));
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // hit-testable everywhere
        if (_minutes.Length == 0) return;
        var label = Label ?? Brushes.Gray;
        var face = new Typeface(FontFamily.Default);
        void Text(string s, double x, double y, double size = 10) =>
            ctx.DrawText(new FormattedText(s, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, label), new Point(x, y));

        // Month names over the week their first day falls in; three weekday names down the side.
        for (int m = 0; m < 12; m++)
        {
            var day = (new DateTime(_first.Year, m + 1, 1) - _first).Days;
            Text(new DateTime(_first.Year, m + 1, 1).ToString("MMM"), Left + Column(day) * (Cell + Gap), 0);
        }
        for (int r = 0; r < 7; r += 2)
            Text(_first.AddDays(((int)_weekStart - (int)_first.DayOfWeek + 7) % 7 + r).ToString("ddd")[..2], 0, Top + r * (Cell + Gap) + Cell / 2 - 7);

        double[] alpha = [0, 0.25, 0.5, 0.75, 1];
        var fill = (Fill as ISolidColorBrush)?.Color ?? Colors.Orange;
        for (int i = 0; i < _minutes.Length; i++)
        {
            var date = _first.AddDays(i);
            int level = Level(_minutes[i]);
            IBrush brush = level == 0 || date > DateTime.Today ? Empty ?? Brushes.Gray : new SolidColorBrush(fill, alpha[level]);
            ctx.DrawRectangle(brush, date == DateTime.Today || _hover == i ? new Pen(label, 1) : null, RectOf(i), 2, 2);
        }

        // The day under the pointer, under the grid.
        if (_hover is { } h)
        {
            var d = _first.AddDays(h);
            Text(d > DateTime.Today ? d.ToString("dddd, d MMMM") : $"{d:dddd, d MMMM} · {Ui.Format(TimeSpan.FromMinutes(_minutes[h]))}",
                Left, Top + 7 * (Cell + Gap) + 4, 11);
        }
        else Text("Less", Bounds.Width - 150, Top + 7 * (Cell + Gap) + 4);
        if (_hover == null)
            for (int l = 0; l < 5; l++)
                ctx.DrawRectangle(l == 0 ? Empty ?? Brushes.Gray : new SolidColorBrush(fill, alpha[l]), null,
                    new Rect(Bounds.Width - 122 + l * 16, Top + 7 * (Cell + Gap) + 6, 11, 11), 2, 2);
        if (_hover == null) Text("More", Bounds.Width - 38, Top + 7 * (Cell + Gap) + 4);
    }
}
