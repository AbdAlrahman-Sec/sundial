using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sundial.App;

// A thin line of recent values (0..1), stretched to its size. No axes, no fill.
public sealed class Sparkline : Control
{
    public const int Capacity = 90;

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Stroke));

    static Sparkline() => AffectsRender<Sparkline>(StrokeProperty);

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    readonly Queue<double> _values = new();

    public void Push(double value)
    {
        _values.Enqueue(value);
        if (_values.Count > Capacity) _values.Dequeue();
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        if (_values.Count < 2 || Stroke == null) return;
        double w = Bounds.Width, h = Bounds.Height, pad = 2;
        double step = w / (Capacity - 1);
        double x = w - step * (_values.Count - 1); // newest value sits at the right edge

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            bool first = true;
            foreach (var v in _values)
            {
                var p = new Point(x, pad + (1 - Math.Clamp(v, 0, 1)) * (h - 2 * pad));
                if (first) { g.BeginFigure(p, false); first = false; }
                else g.LineTo(p);
                x += step;
            }
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(Stroke, 1.4, lineJoin: PenLineJoin.Round, lineCap: PenLineCap.Round), geo);
    }
}
