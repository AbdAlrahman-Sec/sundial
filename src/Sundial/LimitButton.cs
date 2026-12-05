using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace Sundial.App;

// The hourglass button with the daily-limit menu, used by the Day and Apps pages.
public sealed class LimitButton : Button
{
    public static readonly StyledProperty<long> AppIdProperty = AvaloniaProperty.Register<LimitButton, long>(nameof(AppId));
    public static readonly StyledProperty<int?> MinutesProperty = AvaloniaProperty.Register<LimitButton, int?>(nameof(Minutes));

    public long AppId { get => GetValue(AppIdProperty); set => SetValue(AppIdProperty, value); }
    public int? Minutes { get => GetValue(MinutesProperty); set => SetValue(MinutesProperty, value); }

    // Raised after a limit is saved, so open pages can reload.
    public static event Action? Changed;

    static readonly (int Minutes, string Label)[] Choices =
        [(15, "15 minutes"), (30, "30 minutes"), (45, "45 minutes"), (60, "1 hour"), (90, "1 hour 30 minutes"),
         (120, "2 hours"), (180, "3 hours"), (240, "4 hours"), (360, "6 hours")];

    protected override Type StyleKeyOverride => typeof(Button);

    public LimitButton()
    {
        Classes.Add("icon");
        Width = Height = 28;
        ToolTip.SetTip(this, "Daily limit");
        AutomationProperties.SetName(this, "Daily limit");
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M4.5,2 L11.5,2 M4.5,14 L11.5,14 M5.5,2 L5.5,3.5 C5.5,5.5 10.5,6 10.5,8 C10.5,10 5.5,10.5 5.5,12.5 L5.5,14 M10.5,2 L10.5,3.5 C10.5,5.5 5.5,6 5.5,8 C5.5,10 10.5,10.5 10.5,12.5 L10.5,14"),
            StrokeThickness = 1.3, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 16, Height = 16,
        };
        path[!Shape.StrokeProperty] = this[!ForegroundProperty];
        Content = path;

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(Item("No limit", null));
        menu.Items.Add(new Separator());
        foreach (var (m, label) in Choices) menu.Items.Add(Item(label, m));
        Flyout = menu;
    }

    MenuItem Item(string label, int? minutes)
    {
        var item = new MenuItem { Header = label };
        item.Click += (_, _) =>
        {
            try { Data.SetLimit(AppId, minutes); }
            catch (Microsoft.Data.Sqlite.SqliteException) { return; } // agent busy writing: not saved, nothing changes
            Changed?.Invoke();
        };
        return item;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MinutesProperty)
        {
            Classes.Set("on", Minutes != null);
            ToolTip.SetTip(this, Minutes is { } m ? $"Daily limit: {Ui.Format(TimeSpan.FromMinutes(m))}" : "Daily limit");
        }
    }
}
