using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Sundial.App;

// The day as a strip: which app was in front when, coloured by category, with gaps for time away or the PC off. Focus sessions and
// alerts are marked under it. Spans the hours that were used (at least 3), so a short day isn't a sliver.
// A line on it picks one minute: it follows the pointer, a click holds it, and the arrow keys move it.
public sealed class Timeline : Control
{
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<Timeline, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IBrush?> LabelsProperty = AvaloniaProperty.Register<Timeline, IBrush?>(nameof(Labels));
    public static readonly StyledProperty<IBrush?> LineProperty = AvaloniaProperty.Register<Timeline, IBrush?>(nameof(Line));
    public static readonly StyledProperty<IBrush?> FocusLineProperty = AvaloniaProperty.Register<Timeline, IBrush?>(nameof(FocusLine));
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public IBrush? Labels { get => GetValue(LabelsProperty); set => SetValue(LabelsProperty, value); }
    public IBrush? Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); }
    public IBrush? FocusLine { get => GetValue(FocusLineProperty); set => SetValue(FocusLineProperty, value); }
    static Timeline()
    {
        AffectsRender<Timeline>(TrackProperty, LabelsProperty, LineProperty, FocusLineProperty);
        FocusableProperty.OverrideDefaultValue<Timeline>(true);
    }

    // The minute the line is on, or null when it is put away.
    public event Action<DateTime?>? Moved;
    public DateTime? At => _over ?? _held;

    const double Strip = 30, MarkRow = 8, LabelRow = 18;
    List<Stretch> _items = [];
    List<(DateTime Start, DateTime End)> _focus = [];
    List<DateTime> _alerts = [];
    DateTime _from, _to, _day;
    DateTime? _over, _held; // under the pointer (here or on one of the charts), and held by a click or a key

    double Marks => _focus.Count + _alerts.Count > 0 ? MarkRow : 0;

    public void Show(List<Stretch> items, DateTime day, List<(DateTime Start, DateTime End)>? focus = null, List<DateTime>? alerts = null)
    {
        (_items, _focus, _alerts) = (items, focus ?? [], alerts ?? []);
        if (day != _day || items.Count == 0) _over = _held = null; // the same day read again keeps the line where it is
        _day = day;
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
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available) => new(0, Strip + Marks + LabelRow);

    double X(DateTime t) => (t - _from).TotalMilliseconds / (_to - _from).TotalMilliseconds * Bounds.Width;

    // Whole minutes, and none that is still to come.
    static DateTime? Minute(DateTime? t) => t is { } at && at <= DateTime.Now ? at.Date.AddMinutes(Math.Floor(at.TimeOfDay.TotalMinutes)) : null;

    DateTime? Under(PointerEventArgs e) => _items.Count == 0 || Bounds.Width <= 0 ? null
        : Minute(_from + (_to - _from) * Math.Clamp(e.GetPosition(this).X / Bounds.Width, 0, 0.99999));

    void Set(DateTime? over, DateTime? held)
    {
        var was = At;
        (_over, _held) = (over, held);
        if (At == was) return;
        InvalidateVisual();
        Moved?.Invoke(At);
    }

    // The pointer is on this time in one of the charts, or has left them: back to the minute held, if there is one.
    public void Point(DateTime? t) => Set(Minute(t), _held);

    // Moves the line and holds it there. With none yet it starts at the first or last use of the day.
    public void Step(int minutes)
    {
        if (At is not { } at) { ToEnd(minutes < 0); return; }
        var last = _to < DateTime.Now ? _to.AddMinutes(-1) : Minute(DateTime.Now)!.Value;
        var to = at.AddMinutes(minutes);
        Set(null, to < _from ? _from : to > last ? last : to);
    }

    public void ToEnd(bool last)
    {
        if (_items.Count > 0) Set(null, Minute(last ? _items.Max(s => s.End).AddTicks(-1) : _items.Min(s => s.Start)));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var t = Under(e);
        Set(t, e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && t != null ? t : _held);
    }

    protected override void OnPointerExited(PointerEventArgs e) => Set(null, _held);

    // Holds the minute; a click on the line lets it go again.
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Under(e) is not { } t) return;
        Focus(NavigationMethod.Pointer);
        Set(t, _held is { } held && Math.Abs(X(held) - X(t)) < 4 ? null : t);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int step = e.KeyModifiers == KeyModifiers.Shift ? 15 : e.KeyModifiers == KeyModifiers.None ? 1 : 0;
        if (step == 0) return;
        switch (e.Key)
        {
            case Key.Left: Step(-step); break;
            case Key.Right: Step(step); break;
            case Key.Home: ToEnd(false); break;
            case Key.End: ToEnd(true); break;
            case Key.Escape when At != null: Set(null, null); break;
            default: return;
        }
        e.Handled = true;
    }

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width;
        var strip = new RoundedRect(new Rect(0, 0, w, Strip), 6);
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // hover anywhere
        if (Track != null) ctx.DrawRectangle(Track, null, strip);
        if (_items.Count == 0 || w <= 0) return;

        using (ctx.PushClip(strip))
            foreach (var s in _items)
            {
                double x1 = X(s.Start), x2 = Math.Max(X(s.End), x1 + 1); // a short visit still shows
                ctx.FillRectangle(Categories.ColorOf(s.Category), new Rect(x1, 0, x2 - x1, Strip));
            }

        foreach (var (start, end) in _focus)
            if (FocusLine != null) ctx.DrawRectangle(FocusLine, null, new RoundedRect(new Rect(X(start), Strip + 3, Math.Max(X(end) - X(start), 3), 3), 1.5));
        foreach (var t in _alerts)
            if (Labels != null) ctx.DrawEllipse(Labels, null, new Point(X(t), Strip + 4.5), 2, 2);

        if (At is { } at && at >= _from && at < _to && Line != null)
        {
            double x = Math.Clamp(Math.Round(X(at)), 1, w - 1);
            if (Track != null) ctx.FillRectangle(Track, new Rect(x - 2, 0, 4, Strip)); // stands out on any colour
            ctx.FillRectangle(Line, new Rect(x - 1, -3, 2, Strip + 6));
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
            ctx.DrawText(text, new Point(Math.Clamp(x - text.Width / 2, 0, w - text.Width), Strip + Marks + 4));
        }
    }

    // For screen readers: a slider whose value is the minute in words.
    public string Spoken
    {
        get;
        set
        {
            var was = field;
            field = value;
            if (was != value && ControlAutomationPeer.FromElement(this) is { } peer) peer.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, was, value);
        }
    } = "";

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(Timeline owner) : ControlAutomationPeer(owner), IValueProvider
    {
        public bool IsReadOnly => true;
        public string? Value => owner.Spoken;
        public void SetValue(string? value) { }
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override string? GetNameCore() => "Timeline";
    }
}
