using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;

namespace Sundial.App;

// The alert switches and sensitivity, shown on the Alerts page. Saved like every setting, in the agent's database.
public partial class AlertSettings : UserControl
{
    bool _loading;

    public AlertSettings()
    {
        InitializeComponent();
        IconLimit.Data = Ui.KindIcon("limit");
        IconDay.Data = Ui.KindIcon("day");
        IconCpu.Data = Ui.KindIcon("cpu");
        IconDiskIo.Data = Ui.KindIcon("diskio");
        IconMemory.Data = Ui.KindIcon("memory");
        IconTemp.Data = Ui.KindIcon("temp");
        IconLeak.Data = Ui.KindIcon("leak");
        IconReview.Data = Ui.KindIcon("review");
        IconDisk.Data = Ui.KindIcon("disk");
        IconRestart.Data = Ui.KindIcon("restart");
        IconStartup.Data = Ui.KindIcon("startup");
        IconPrivacy.Data = Ui.KindIcon("privacy");
        IconRemote.Data = Ui.KindIcon("remote");
        IconProtection.Data = Ui.KindIcon("protection");
    }

    public void Load()
    {
        _loading = true;
        var s = Data.Settings();
        foreach (var sw in this.GetLogicalDescendants().OfType<ToggleSwitch>().Where(t => t.Tag is string))
            sw.IsChecked = s.GetValueOrDefault("alert." + sw.Tag) != "0";
        ShowSensitivity(s.GetValueOrDefault("sensitivity", "normal"));
        _loading = false;
    }

    void OnSensitivity(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string level } && SettingsPage.Save("sensitivity", level)) ShowSensitivity(level);
    }

    // Mirrors the agent's Thresholds (Rules.cs) so each row says exactly when it fires.
    void ShowSensitivity(string level)
    {
        if (level is not ("low" or "high")) level = "normal";
        foreach (var c in Sensitivity.Children) c.Classes.Set("on", (c as Button)?.Tag as string == level);
        var (text, cpu, mem, day) = level switch
        {
            "low" => ("Only clear outliers. Fewer notifications.",
                "An app you're not using takes 35% of the CPU for 20 minutes.",
                "An app uses 4× its usual memory, and over 2 GB.",
                "Today reaches double your 7-day average, and at least 2 hours more."),
            "high" => ("Catches smaller changes. More notifications.",
                "An app you're not using takes 10% of the CPU for 5 minutes.",
                "An app uses 2× its usual memory, and over 512 MB.",
                "Today runs 25% over your 7-day average, and at least 30 minutes more."),
            _ => ("For background CPU, memory and high screen time. Limits are exact.",
                "An app you're not using takes 20% of the CPU for 10 minutes.",
                "An app uses 3× its usual memory, and over 1 GB.",
                "Today runs 50% over your 7-day average, and at least an hour more."),
        };
        SensitivityText.Text = text;
        CpuText.Text = cpu;
        MemText.Text = mem;
        DayText.Text = day;
    }

    void OnAlert(object? sender, RoutedEventArgs e)
    {
        if (_loading || sender is not ToggleSwitch { Tag: string kind } sw) return;
        if (!SettingsPage.Save("alert." + kind, sw.IsChecked == true ? "1" : "0")) Load(); // not saved: show what is really stored
    }
}
