using Avalonia.Platform.Storage;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.LogicalTree;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace Sundial.App;

// Settings live in the agent's database (it re-reads them once a minute); the theme stays a UI-only file.
public partial class SettingsPage : UserControl
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string AgentExe => Path.Combine(AppContext.BaseDirectory, "Sundial.Agent.exe");
    bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
        IconLimit.Data = Ui.KindIcon("limit");
        IconDay.Data = Ui.KindIcon("day");
        IconCpu.Data = Ui.KindIcon("cpu");
        IconMemory.Data = Ui.KindIcon("memory");
        IconTemp.Data = Ui.KindIcon("temp");
        IconReview.Data = Ui.KindIcon("review");
        IconDisk.Data = Ui.KindIcon("disk");
        IconStartup.Data = Ui.KindIcon("startup");
        IconPrivacy.Data = Ui.KindIcon("privacy");
        DataPath.Text = Data.Dir;
        Version.Text = $"Sundial {typeof(SettingsPage).Assembly.GetName().Version?.ToString(3)}";
    }

    public void Load()
    {
        _loading = true;
        var s = Data.Settings();
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
            Startup.IsChecked = run?.GetValue("Sundial") != null;

        var idle = s.GetValueOrDefault("idle_minutes", "5");
        foreach (var c in Idle.Children) c.Classes.Set("on", (c as Button)?.Tag as string == idle);
        foreach (var sw in this.GetLogicalDescendants().OfType<ToggleSwitch>().Where(t => t.Tag is string))
            sw.IsChecked = s.GetValueOrDefault("alert." + sw.Tag) != "0";
        foreach (var c in Themes.Children) c.Classes.Set("on", (c as Button)?.Tag as string == App.Theme);
        ShowSensitivity(s.GetValueOrDefault("sensitivity", "normal"));
        var keep = s.GetValueOrDefault("history_days", "90");
        foreach (var c in History.Children) c.Classes.Set("on", (c as Button)?.Tag as string == keep);
        _loading = false;
    }

    void OnStartup(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (Startup.IsChecked == true) run.SetValue("Sundial", $"\"{AgentExe}\"");
        else run.DeleteValue("Sundial", throwOnMissingValue: false);
    }

    void OnIdle(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string minutes } && Save("idle_minutes", minutes))
            foreach (var c in Idle.Children) c.Classes.Set("on", c == sender);
    }

    void OnSensitivity(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string level } && Save("sensitivity", level)) ShowSensitivity(level);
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
        if (!Save("alert." + kind, sw.IsChecked == true ? "1" : "0")) Load(); // not saved: show what is really stored
    }

    void OnTheme(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string theme }) return;
        App.SetTheme(theme);
        foreach (var c in Themes.Children) c.Classes.Set("on", c == sender);
    }

    void OnHistory(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string days } && Save("history_days", days))
            foreach (var c in History.Children) c.Classes.Set("on", c == sender);
    }

    async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
        var picked = await sp.OpenFolderPickerAsync(new() { Title = "Export to folder" });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } folder) return;
        try
        {
            var files = Data.Export(folder);
            ExportText.Text = $"Saved {string.Join(" and ", files.Select(Path.GetFileName))}.";
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or SqliteException) { ExportText.Text = "Couldn't export: " + x.Message; }
    }

    async void OnBackup(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
        var file = await sp.SaveFilePickerAsync(new()
        {
            Title = "Back up Sundial", SuggestedFileName = $"Sundial backup {DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}.db",
            DefaultExtension = "db", FileTypeChoices = [new("Sundial database") { Patterns = ["*.db"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            if (File.Exists(path)) File.Delete(path); // the picker already asked to replace it
            Data.Backup(path);
            ExportText.Text = $"Backed up to {path}.";
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or SqliteException) { ExportText.Text = "Couldn't back up: " + x.Message; }
    }

    void OnFolder(object? sender, RoutedEventArgs e) => Process.Start("explorer.exe", Data.Dir)?.Dispose();

    static bool Save(string key, string value)
    {
        try { Data.SetSetting(key, value); return true; }
        catch (SqliteException) { return false; } // agent busy writing for over 5 s: try again later
    }
}
