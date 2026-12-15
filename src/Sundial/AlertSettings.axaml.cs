using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sundial.App;

// The Alert settings page: which alerts are on, the numbers that set them off, how each one shows and how often it may repeat.
// Saved like every setting, in the agent's database; AlertConfig (shared with the agent) holds the numbers and their presets.
public partial class AlertSettings : UserControl
{
    static readonly (string Section, (string Kind, string Title, string Text)[] Alerts)[] Table =
    [
        ("Habits", [
            ("limit", "App limits", "Before an app reaches its daily limit, when it does, then every 30 minutes over."),
            ("day", "High screen time", "Today's screen time runs well over your own 7-day average. Once a day."),
            ("review", "Weekly review", "On the first day of the week: last week's screen time against the week before."),
            ("focus", "Focus sessions", "When a focus session ends, with how many distractions it kept away."),
            ("goal", "Goals", "When you reach one of your daily goals. Once a day per goal."),
        ]),
        ("Performance", [
            ("cpu", "Busy in the background", "An app you're not using keeps the processor busy."),
            ("diskio", "Heavy disk activity", "An app you're not using reads and writes a lot. A big download counts too."),
            ("memory", "Unusual memory use", "An app uses far more memory than it usually does, or the PC runs low on memory."),
            ("leak", "Memory leak", "A program's memory keeps climbing for 2 hours, at least 1.5×, without coming back down."),
            ("temp", "Running hot", "A part stays at or above this temperature for 5 minutes."),
        ]),
        ("Upkeep", [
            ("disk", "Disk almost full", "A drive is running out of space. Once a day per drive."),
            ("restart", "Restart needed", "The PC hasn't restarted in a while (then every 3 days), or Windows Update has waited a day for one."),
        ]),
        ("Security", [
            ("startup", "New startup program", "Something new set to start with Windows, so you can remove it if you didn't add it."),
            ("privacy", "Camera and microphone", "When an app starts using your camera or microphone. Once a day per app."),
            ("remote", "Remote access", "When Remote Desktop gets turned on, or someone connects to your session remotely."),
            ("protection", "Protection off", "When Windows Security says your antivirus or firewall is off, or virus protection is out of date."),
        ]),
    ];

    bool _loading;
    readonly HashSet<string> _open = []; // alerts whose options are shown; kept across reloads

    public AlertSettings() => InitializeComponent();

    public void Load()
    {
        _loading = true;
        var s = Data.Settings();
        Sound.IsChecked = s.GetValueOrDefault("alert.sound") != "0";
        var level = s.GetValueOrDefault("sensitivity") is { } l && l is "low" or "high" or "custom" ? l : "normal";
        foreach (var c in Sensitivity.Children) c.Classes.Set("on", (c as Button)?.Tag as string == level);
        SensitivityText.Text = level switch
        {
            "low" => "Only clear outliers. Fewer notifications.",
            "high" => "Catches smaller changes. More notifications.",
            "custom" => "Your own numbers. Pick a preset to go back to it.",
            _ => "A balance for most people. Change any number below to make it your own.",
        };

        Sections.Children.Clear();
        foreach (var (section, alerts) in Table)
        {
            var rows = new StackPanel();
            foreach (var (kind, title, text) in alerts) rows.Children.Add(Row(kind, title, text, s));
            Sections.Children.Add(new StackPanel
            {
                Children = { new TextBlock { Classes = { "h2" }, Text = section }, new Border { Classes = { "group" }, Padding = new(16, 0), Child = rows } },
            });
        }
        _loading = false;
    }

    // One alert: icon, name and what it means, its switch; click the name for its numbers, style and repeat limit.
    Control Row(string kind, string title, string text, Dictionary<string, string> s)
    {
        bool on = s.GetValueOrDefault("alert." + kind) != "0", open = _open.Contains(kind);
        var style = AlertConfig.Style(s, kind);
        var repeat = AlertConfig.Repeat(s, kind);
        var summary = $"{AlertConfig.Styles.First(x => x.Style == style).Label} · {AlertConfig.Repeats.FirstOrDefault(x => x.Minutes == repeat, AlertConfig.Repeats[0]).Label}";

        var head = new Grid { ColumnDefinitions = new("30,12,*,16,Auto,10,12") };
        head.Children.Add(Filled(new Border
        {
            Width = 30, Height = 30, CornerRadius = new(8), VerticalAlignment = VerticalAlignment.Top,
            Child = new Avalonia.Controls.Shapes.Path { Classes = { "kind" }, Data = Ui.KindIcon(kind), StrokeThickness = 1.3, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 16, Height = 16 },
        }));
        head.Children.Add(At(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Classes = { "title" }, Text = title }, new TextBlock { Classes = { "muted" }, Text = text, TextWrapping = TextWrapping.Wrap } },
        }, 2));
        head.Children.Add(At(new TextBlock { Classes = { "muted" }, Text = on ? summary : "Off", VerticalAlignment = VerticalAlignment.Center }, 4));
        head.Children.Add(At(new Avalonia.Controls.Shapes.Path
        {
            Classes = { "chevron" }, Data = Geometry.Parse(open ? "M2.5,4 L6,7.5 L9.5,4" : "M4,2.5 L7.5,6 L4,9.5"), StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center,
        }, 6));
        var openButton = new Button { Classes = { "open" }, Content = head };
        Avalonia.Automation.AutomationProperties.SetName(openButton, $"{title} options");
        openButton.Click += (_, _) => { if (!_open.Remove(kind)) _open.Add(kind); Load(); };

        var toggle = new ToggleSwitch { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new(16, 0, 0, 0) };
        Avalonia.Automation.AutomationProperties.SetName(toggle, title);
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            SettingsPage.Save("alert." + kind, toggle.IsChecked == true ? "1" : "0");
            Load(); // the summary says Off, or what it is set to
        };

        var top = new Grid { ColumnDefinitions = new("*,Auto"), Children = { openButton, At(toggle, 1) } };
        var body = new StackPanel { Spacing = 10, Children = { top } };
        if (open) body.Children.Add(Options(kind, s));
        return new Border { Classes = { "row" }, Child = body };
    }

    // The alert's numbers (if it has any), then Show as and Repeat.
    Control Options(string kind, Dictionary<string, string> s)
    {
        var panel = new StackPanel { Spacing = 10, Margin = new(42, 2, 0, 4) };
        if (AlertConfig.Knobs.TryGetValue(kind, out var knobs))
        {
            var line = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            foreach (var k in knobs)
            {
                line.Children.Add(new TextBlock { Text = k.Label, VerticalAlignment = VerticalAlignment.Center });
                var box = new NumericUpDown
                {
                    Minimum = (decimal)k.Min, Maximum = (decimal)k.Max, Increment = k.Min % 1 == 0 ? 1 : 0.5m, // 0.5 steps only for "× its usual" FormatString = "0.#",
                    Value = (decimal)AlertConfig.Value(s, k.Key), VerticalAlignment = VerticalAlignment.Center, ClipValueToMinMax = true,
                };
                Avalonia.Automation.AutomationProperties.SetName(box, $"{k.Label} ({k.Unit})");
                box.ValueChanged += (_, e) => OnKnob(k, e.NewValue);
                line.Children.Add(box);
                line.Children.Add(new TextBlock { Classes = { "muted" }, Text = k.Unit, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) });
            }
            panel.Children.Add(Labeled("When", line));
        }
        panel.Children.Add(Labeled("Show as", Pills(AlertConfig.Styles.Select(x => (x.Style, x.Label)), AlertConfig.Style(s, kind), v => Save("style." + kind, v))));
        panel.Children.Add(Labeled("Repeat", Pills(AlertConfig.Repeats.Select(x => (x.Minutes.ToString(), x.Label)), AlertConfig.Repeat(s, kind).ToString(), v => Save("repeat." + kind, v))));
        panel.Children.Add(new TextBlock
        {
            Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Text = "Banner pops up and stays in the notification center. Silent goes straight to the notification center. Sundial only keeps it in History.",
        });
        return panel;
    }

    static Control Labeled(string label, Control content)
    {
        var g = new Grid { ColumnDefinitions = new("80,*") };
        g.Children.Add(new TextBlock { Classes = { "muted" }, Text = label, VerticalAlignment = VerticalAlignment.Center });
        g.Children.Add(At(content, 1));
        return g;
    }

    static Control Pills(IEnumerable<(string Value, string Label)> options, string current, Action<string> pick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (value, label) in options)
        {
            var b = new Button { Classes = { "pill" }, Content = label };
            b.Classes.Set("on", value == current);
            b.Click += (_, _) => pick(value);
            row.Children.Add(b);
        }
        return Filled(new Border { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new(8), Padding = new(2), Child = row });
    }

    void Save(string key, string value)
    {
        SettingsPage.Save(key, value);
        Load();
    }

    // A number changed by hand. The first one turns the preset into Custom, keeping every other number where the preset had it.
    void OnKnob(Knob k, decimal? value)
    {
        if (_loading || value is not { } v) return;
        var s = Data.Settings();
        if (s.GetValueOrDefault("sensitivity") != "custom")
        {
            foreach (var other in AlertConfig.Knobs.Values.SelectMany(x => x))
                SettingsPage.Save("t." + other.Key, AlertConfig.Value(s, other.Key).ToString(CultureInfo.InvariantCulture));
            SettingsPage.Save("sensitivity", "custom");
        }
        SettingsPage.Save("t." + k.Key, ((double)v).ToString(CultureInfo.InvariantCulture));
        if (s.GetValueOrDefault("sensitivity") != "custom") Load(); // the presets now show Custom
    }

    void OnSensitivity(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string level }) Save("sensitivity", level);
    }

    void OnSound(object? sender, RoutedEventArgs e)
    {
        if (!_loading) SettingsPage.Save("alert.sound", Sound.IsChecked == true ? "1" : "0");
    }

    static T At<T>(T c, int column) where T : Control { Grid.SetColumn(c, column); return c; }
    static Border Filled(Border b) { b.Bind(Border.BackgroundProperty, b.GetResourceObservable("Fill")); return b; }
}
