using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Sundial.App;

// One value (0..1) across a whole day: x is the time of day, gaps where nothing was recorded (PC off, agent stopped).
public sealed class DayLine : Control
{
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<DayLine, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<DayLine, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IReadOnlyList<(TimeSpan At, double Value)>?> PointsProperty =
        AvaloniaProperty.Register<DayLine, IReadOnlyList<(TimeSpan At, double Value)>?>(nameof(Points));

    public static readonly StyledProperty<string> UnitProperty = AvaloniaProperty.Register<DayLine, string>(nameof(Unit), "percent");

    static DayLine() => AffectsRender<DayLine>(StrokeProperty, TrackProperty, PointsProperty);

    // How the hover label reads a value: "percent" (0..1) or "celsius" (stored as (c - 20) / 80).
    public string Unit { get => GetValue(UnitProperty); set => SetValue(UnitProperty, value); }

    double? _hoverX;

    protected override void OnPointerMoved(PointerEventArgs e) { _hoverX = e.GetPosition(this).X; InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { _hoverX = null; InvalidateVisual(); }

    public string Label(double value) => Unit == "celsius" ? $"{value * 80 + 20:0}°" : $"{value * 100:0}%";

    // The recorded point nearest a time, if one lies within the gap that breaks the line.
    public static int? Nearest(IReadOnlyList<(TimeSpan At, double Value)> points, TimeSpan at)
    {
        int? best = null;
        for (int i = 0; i < points.Count; i++)
            if ((points[i].At - at).Duration() <= Gap / 2 && (best == null || (points[i].At - at).Duration() < (points[best.Value].At - at).Duration())) best = i;
        return best;
    }

    // Settable from a binding, or through Show.
    public IReadOnlyList<(TimeSpan At, double Value)>? Points { get => GetValue(PointsProperty); set => SetValue(PointsProperty, value); }

    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    static readonly TimeSpan Gap = TimeSpan.FromMinutes(12);
    // At: time since the day's midnight.
    public void Show(IReadOnlyList<(TimeSpan At, double Value)> points) => Points = points;

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Bounds.Height, pad = 2;
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // hover anywhere on the line's strip
        if (Track != null) ctx.DrawLine(new Pen(Track, 1), new Point(0, h - 0.5), new Point(w, h - 0.5));
        var _points = Points ?? [];
        if (_points.Count == 0 || Stroke == null) return;

        Point At((TimeSpan At, double Value) p) => new(p.At.TotalHours / 24 * w, pad + (1 - Math.Clamp(p.Value, 0, 1)) * (h - 2 * pad));
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            for (int i = 0; i < _points.Count; i++)
            {
                bool start = i == 0 || _points[i].At - _points[i - 1].At > Gap;
                bool alone = start && (i + 1 == _points.Count || _points[i + 1].At - _points[i].At > Gap);
                var p = At(_points[i]);
                if (start)
                {
                    if (i > 0) g.EndFigure(false);
                    g.BeginFigure(p, false);
                    if (alone) g.LineTo(p + new Point(1.5, 0)); // a lone sample still shows as a dot
                }
                else g.LineTo(p);
            }
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(Stroke, 1.4, lineJoin: PenLineJoin.Round, lineCap: PenLineCap.Round), geo);

        // Under the pointer: a dot on the line and its time and value beside it.
        if (_hoverX is not { } x || w <= 0 || Nearest(_points, TimeSpan.FromHours(Math.Clamp(x / w, 0, 1) * 24)) is not { } n) return;
        var pt = At(_points[n]);
        var text = Track ?? Stroke;
        ctx.DrawLine(new Pen(text, 0.5), new Point(pt.X, 0), new Point(pt.X, h));
        ctx.DrawEllipse(Stroke, null, pt, 3, 3);
        var label = new FormattedText($"{DateTime.Today.Add(_points[n].At):HH:mm} · {Label(_points[n].Value)}",
            System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, weight: FontWeight.SemiBold), 11, Stroke);
        double lx = pt.X + 6 + label.Width > w ? pt.X - 6 - label.Width : pt.X + 6;
        ctx.DrawText(label, new Point(lx, Math.Max(0, pt.Y - label.Height - 2)));
    }
}
