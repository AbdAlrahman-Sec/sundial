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

    void OnFolder(object? sender, RoutedEventArgs e) => Process.Start("explorer.exe", Data.Dir)?.Dispose();

    static bool Save(string key, string value)
    {
        try { Data.SetSetting(key, value); return true; }
        catch (SqliteException) { return false; } // agent busy writing for over 5 s: try again later
    }
}
