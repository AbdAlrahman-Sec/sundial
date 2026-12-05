using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sundial.App;

// Thin usage bar: used time, the part over the limit in the alert color, and a tick where the limit is.
public sealed class UsageBar : Control
{
    public static readonly StyledProperty<double> UsedProperty = AvaloniaProperty.Register<UsageBar, double>(nameof(Used));
    public static readonly StyledProperty<double> LimitProperty = AvaloniaProperty.Register<UsageBar, double>(nameof(Limit), -1);
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<UsageBar, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<UsageBar, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> OverProperty = AvaloniaProperty.Register<UsageBar, IBrush?>(nameof(Over));
    public static readonly StyledProperty<IBrush?> TickProperty = AvaloniaProperty.Register<UsageBar, IBrush?>(nameof(Tick));

    static UsageBar() => AffectsRender<UsageBar>(UsedProperty, LimitProperty, TrackProperty, FillProperty, OverProperty, TickProperty);

    /// <summary>Used share of the bar, 0..1.</summary>
    public double Used { get => GetValue(UsedProperty); set => SetValue(UsedProperty, value); }
    /// <summary>Limit position, 0..1, or negative for no limit.</summary>
    public double Limit { get => GetValue(LimitProperty); set => SetValue(LimitProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? Over { get => GetValue(OverProperty); set => SetValue(OverProperty, value); }
    public IBrush? Tick { get => GetValue(TickProperty); set => SetValue(TickProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = 6, y = (Bounds.Height - h) / 2, r = h / 2;
        if (w < 2) return; // not laid out yet
        double used = Math.Clamp(Used, 0, 1) * w;
        bool hasLimit = Limit >= 0;
        double limit = Math.Clamp(Limit, 0, 1) * w;

        ctx.DrawRectangle(Track, null, new RoundedRect(new Rect(0, y, w, h), r));
        if (hasLimit && used > limit)
        {
            ctx.DrawRectangle(Over, null, new RoundedRect(new Rect(0, y, used, h), r));
            ctx.DrawRectangle(Fill, null, new RoundedRect(new Rect(0, y, limit, h), r, 0, 0, r));
        }
        else if (used > 0)
            ctx.DrawRectangle(Fill, null, new RoundedRect(new Rect(0, y, Math.Max(used, h), h), r));

        if (hasLimit)
            ctx.DrawRectangle(Tick, null, new RoundedRect(new Rect(Math.Clamp(limit - 1, 0, w - 2), y - 4, 2, h + 8), 1));
    }
}
