using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sundial.App;

// One value (0..1) across a whole day: x is the time of day, gaps where nothing was recorded (PC off, agent stopped).
public sealed class DayLine : Control
{
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<DayLine, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<DayLine, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IReadOnlyList<(TimeSpan At, double Value)>?> PointsProperty =
        AvaloniaProperty.Register<DayLine, IReadOnlyList<(TimeSpan At, double Value)>?>(nameof(Points));

    static DayLine() => AffectsRender<DayLine>(StrokeProperty, TrackProperty, PointsProperty);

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
    }
}
