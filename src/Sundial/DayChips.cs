using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Sundial.App;

// Seven small buttons, one per weekday in the order Windows starts the week; each click turns a day on or off.
public sealed class DayChips : Border
{
    readonly List<(DayOfWeek Day, Button Button)> _buttons = [];
    int _days;

    // A bit per weekday, see LimitPlan.
    public int Days { get => _days; set { _days = value; Mark(); } }
    public event Action? Changed;

    public DayChips()
    {
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(2);
        HorizontalAlignment = HorizontalAlignment.Left;
        this.Bind(BackgroundProperty, this.GetResourceObservable("Fill"));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)Ui.FirstDayOfWeek() + i) % 7);
            var b = new Button { Classes = { "pill" }, Content = day.ToString()[..2], Width = 34, Padding = default, HorizontalContentAlignment = HorizontalAlignment.Center };
            b.Click += (_, _) => { Days ^= 1 << (int)day; Changed?.Invoke(); };
            _buttons.Add((day, b));
            row.Children.Add(b);
        }
        Child = row;
        Mark();
    }

    void Mark()
    {
        foreach (var (day, b) in _buttons)
        {
            bool on = LimitPlan.Has(_days, day);
            b.Classes.Set("on", on);
            b.Opacity = on ? 1 : 0.55;
            AutomationProperties.SetName(b, $"{day}, {(on ? "on" : "off")}");
        }
    }
}
