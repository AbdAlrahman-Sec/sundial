using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sundial.App;

// The daily-limit menu for one app (or, with Category set, one category): an hourglass on the Day and Apps pages, a labelled pill ("1h a day") on the Limits page.
public sealed class LimitButton : Button
{
    public static readonly StyledProperty<long> AppIdProperty = AvaloniaProperty.Register<LimitButton, long>(nameof(AppId));
    public static readonly StyledProperty<int?> MinutesProperty = AvaloniaProperty.Register<LimitButton, int?>(nameof(Minutes));

    public long AppId { get => GetValue(AppIdProperty); set => SetValue(AppIdProperty, value); }
    public int? Minutes { get => GetValue(MinutesProperty); set => SetValue(MinutesProperty, value); }

    public static readonly StyledProperty<string?> CategoryProperty = AvaloniaProperty.Register<LimitButton, string?>(nameof(Category));
    public string? Category { get => GetValue(CategoryProperty); set => SetValue(CategoryProperty, value); }

    bool _labeled;
    public bool Labeled { get => _labeled; set { _labeled = value; Refresh(); } }

    // Raised after a limit is saved, so open pages can reload.
    public static event Action? Changed;

    const int MinLimit = 5, MaxLimit = 12 * 60;
    static readonly int[] Quick = [15, 30, 60, 120, 240];

    protected override Type StyleKeyOverride => typeof(Button);

    public LimitButton()
    {
        AutomationProperties.SetName(this, "Daily limit");
        Flyout = Editor();
        Refresh();
    }

    // A small editor: the time in large type, a slider, exact hours/minutes boxes, quick picks, then Set or Remove.
    Flyout Editor()
    {
        int pending = 60;
        long target = 0; // the app (or category) when the editor opened: a page reload can hand this button another one meanwhile
        string? category = null;
        bool sync = false;
        var big = new TextBlock { FontSize = 26, FontWeight = FontWeight.SemiBold };
        var block = new ToggleSwitch { OnContent = null, OffContent = null, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider { Minimum = MinLimit, Maximum = MaxLimit, SmallChange = 5, LargeChange = 30, TickFrequency = 5, IsSnapToTickEnabled = true };
        var hours = new NumericUpDown { Minimum = 0, Maximum = MaxLimit / 60, Increment = 1, FormatString = "0", Width = 118 };
        var mins = new NumericUpDown { Minimum = 0, Maximum = 59, Increment = 5, FormatString = "0", Width = 118 };
        AutomationProperties.SetName(slider, "Limit time");
        AutomationProperties.SetName(hours, "Hours");
        AutomationProperties.SetName(mins, "Minutes");

        void Show(int m)
        {
            pending = Math.Clamp(m, MinLimit, MaxLimit);
            sync = true;
            slider.Value = pending;
            hours.Value = pending / 60;
            mins.Value = pending % 60;
            big.Text = Ui.Short(pending) + " a day";
            sync = false;
        }
        slider.ValueChanged += (_, e) => { if (!sync) Show((int)Math.Round(e.NewValue)); };
        hours.ValueChanged += (_, _) => { if (!sync) Show((int)(hours.Value ?? 0) * 60 + (int)(mins.Value ?? 0)); };
        mins.ValueChanged += (_, _) => { if (!sync) Show((int)(hours.Value ?? 0) * 60 + (int)(mins.Value ?? 0)); };

        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void Save(int? minutes)
        {
            try
            {
                if (category != null) Data.SetCategoryLimit(category, minutes);
                else Data.SetLimit(target, minutes, block.IsChecked == true);
            }
            catch (Microsoft.Data.Sqlite.SqliteException) { return; } // agent busy writing: not saved, the editor stays open
            flyout.Hide();
            Changed?.Invoke();
        }

        var quick = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var q in Quick)
        {
            var b = new Button { Classes = { "pill" }, Content = Ui.Short(q), Padding = new Thickness(10, 0) };
            b.Click += (_, _) => Show(q);
            quick.Children.Add(b);
        }

        // Apps only: a category spans many apps, so blocking stays per app.
        AutomationProperties.SetName(block, "Block when time is up");
        var blockText = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Block when time's up", FontWeight = FontWeight.Medium },
                new TextBlock { Text = "After a 2-minute warning, minimizes it whenever it's opened, until tomorrow.", Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap },
            },
        };
        var blockRow = new Grid { ColumnDefinitions = new("*,8,Auto"), Children = { blockText, block } };
        Grid.SetColumn(block, 2);

        var remove = new Button { Classes = { "flat" }, Content = "Remove limit", HorizontalAlignment = HorizontalAlignment.Stretch };
        var set = new Button { Classes = { "primary" }, Content = "Set limit" };
        remove.Click += (_, _) => Save(null);
        set.Click += (_, _) => Save(pending);
        var buttons = new Grid { ColumnDefinitions = new("*,8,*"), Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetColumn(set, 2);
        buttons.Children.AddRange([remove, set]);

        Control Labeled(string label, Control box) => new StackPanel
        {
            Spacing = 4, Children = { new TextBlock { Text = label, Classes = { "caption" } }, box },
        };
        var boxes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Labeled("HOURS", hours), Labeled("MINUTES", mins) } };

        var chips = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left, Child = quick };
        chips.Bind(Border.BackgroundProperty, chips.GetResourceObservable("Fill"));
        var panel = new StackPanel
        {
            Width = 244, Spacing = 10,
            Children = { new TextBlock { Text = "DAILY LIMIT", Classes = { "caption" } }, big, slider, boxes, chips, blockRow, buttons },
        };
        panel.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Save(pending); };
        flyout.Content = panel;
        flyout.Opening += (_, _) =>
        {
            target = AppId;
            category = Category;
            Show(Minutes ?? 60);
            remove.IsEnabled = Minutes != null;
            blockRow.IsVisible = category == null;
            block.IsChecked = category == null && Minutes != null && Data.Blocks(target);
        };
        return flyout;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MinutesProperty) Refresh();
    }

    void Refresh()
    {
        Classes.Set("on", Minutes != null);
        Classes.Set("icon", !_labeled);
        Classes.Set("value", _labeled);
        if (_labeled)
        {
            ClearValue(WidthProperty); ClearValue(HeightProperty); // the "value" style sizes it
            Content = Pill(Minutes is { } m ? $"{Ui.Short(m)} a day" : "No limit");
            ToolTip.SetTip(this, null);
            return;
        }
        Width = Height = 28;
        ToolTip.SetTip(this, Minutes is { } min ? $"Daily limit: {Ui.Format(TimeSpan.FromMinutes(min))}" : "Daily limit");
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M4.5,2 L11.5,2 M4.5,14 L11.5,14 M5.5,2 L5.5,3.5 C5.5,5.5 10.5,6 10.5,8 C10.5,10 5.5,10.5 5.5,12.5 L5.5,14 M10.5,2 L10.5,3.5 C10.5,5.5 5.5,6 5.5,8 C5.5,10 10.5,10.5 10.5,12.5 L10.5,14"),
            StrokeThickness = 1.3, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 16, Height = 16,
        };
        path[!Shape.StrokeProperty] = this[!ForegroundProperty];
        Content = path;
    }

    // Text with a small chevron: a value you click to change. Shared with the custom alert rows.
    public static Control Pill(string text)
    {
        var chevron = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M2.5,4.5 L6,8 L9.5,4.5"), StrokeThickness = 1.4, StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round, Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { label, chevron } };
    }
}
