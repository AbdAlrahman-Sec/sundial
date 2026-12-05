using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Sundial.App;

// The day as a strip: which app was in front when, coloured by category, with gaps for time away or the PC off.
// Spans the hours that were used (at least 3), so a short day isn't a sliver.
public sealed class Timeline : Control
{
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<Timeline, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IBrush?> LabelsProperty = AvaloniaProperty.Register<Timeline, IBrush?>(nameof(Labels));
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public IBrush? Labels { get => GetValue(LabelsProperty); set => SetValue(LabelsProperty, value); }
    static Timeline() => AffectsRender<Timeline>(TrackProperty, LabelsProperty);

    // The stretch under the pointer, or null when it leaves one.
    public event Action<Stretch?>? Hovered;

    const double Strip = 30, LabelRow = 18;
    List<Stretch> _items = [];
    DateTime _from, _to;
    int? _hover;

    public void Show(List<Stretch> items, DateTime day)
    {
        _items = items;
        _hover = null;
        if (items.Count > 0)
        {
            var first = items.Min(s => s.Start);
            var last = items.Max(s => s.End);
            _from = first.Date.AddHours(first.Hour);
            _to = last.Date.AddHours(Math.Ceiling((last - last.Date).TotalHours));
            if (_to - _from < TimeSpan.FromHours(3))
            {
                _to = _from.AddHours(3) < day.AddDays(1) ? _from.AddHours(3) : day.AddDays(1);
                _from = _to.AddHours(-3);
            }
        }
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available) => new(0, Strip + LabelRow);

    double X(DateTime t) => (t - _from).TotalMilliseconds / (_to - _from).TotalMilliseconds * Bounds.Width;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var x = e.GetPosition(this).X;
        int? hit = null;
        for (int i = 0; i < _items.Count && hit == null; i++)
            if (x >= X(_items[i].Start) - 2 && x <= Math.Max(X(_items[i].End), X(_items[i].Start) + 1) + 2) hit = i;
        if (hit == _hover) return;
        _hover = hit;
        InvalidateVisual();
        Hovered?.Invoke(hit is { } h ? _items[h] : null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        if (_hover == null) return;
        _hover = null;
        InvalidateVisual();
        Hovered?.Invoke(null);
    }

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width;
        var strip = new RoundedRect(new Rect(0, 0, w, Strip), 6);
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // hover anywhere
        if (Track != null) ctx.DrawRectangle(Track, null, strip);
        if (_items.Count == 0 || w <= 0) return;

        using (ctx.PushClip(strip))
            for (int i = 0; i < _items.Count; i++)
            {
                double x1 = X(_items[i].Start), x2 = Math.Max(X(_items[i].End), x1 + 1); // a short visit still shows
                using (ctx.PushOpacity(_hover == null || _hover == i ? 1 : 0.35))
                    ctx.FillRectangle(Categories.ColorOf(_items[i].Category), new Rect(x1, 0, x2 - x1, Strip));
            }

        // Hour labels, as many as fit.
        if (Labels == null) return;
        double hours = (_to - _from).TotalHours;
        int step = new[] { 1, 2, 3, 4, 6 }.FirstOrDefault(s => w / hours * s >= 44, 6);
        for (int h = 0; h <= hours; h += step)
        {
            var text = new FormattedText(_from.AddHours(h).ToString("HH:mm"), System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, Typeface.Default, 11, Labels);
            double x = h / hours * w;
            ctx.DrawText(text, new Point(Math.Clamp(x - text.Width / 2, 0, w - text.Width), Strip + 4));
        }
    }
}
