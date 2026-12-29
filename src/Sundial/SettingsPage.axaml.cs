using Avalonia.Platform.Storage;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace Sundial.App;

// Settings live in the agent's database (it re-reads them once a minute); the theme stays a UI-only file.
public partial class SettingsPage : UserControl
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string AgentExe => Path.Combine(AppContext.BaseDirectory, "Sundial.Agent.exe");
    bool _loading;
    const string Latest = "https://github.com/AbdAlrahman-Sec/sundial/releases/latest";
    static readonly Version Mine = typeof(SettingsPage).Assembly.GetName().Version!;
    bool _newer;

    public SettingsPage()
    {
        InitializeComponent();
        DataPath.Text = Data.Dir;
        VersionText.Text = $"Sundial {Mine.ToString(3)}";
        ShowMcp();
        if (!Package.IsStore) return;
        Startup.IsVisible = UpdateButton.IsVisible = false;
        StartupWindows.IsVisible = true;
        StartupText.Text = "Windows Settings, under Startup, decides whether Sundial starts when you sign in.";
        UpdateText.Text = "Updates come through the Microsoft Store.";
        ExportText.Text += " Uninstalling Sundial deletes its data, so back up first if you want to keep it.";
    }

    // What to paste into an AI app to connect it: Claude Code's command, or the settings-file entry most other apps take.
    public static string McpSetup(string exe, bool changes, bool json) => json
        ? $$"""{ "mcpServers": { "sundial": { "command": {{JsonValue.Create(exe).ToJsonString()}}, "args": ["--mcp"{{(changes ? ", \"--allow-changes\"" : "")}}] } } }"""
        : $"claude mcp add sundial -- \"{exe}\" --mcp{(changes ? " --allow-changes" : "")}";

    void ShowMcp(object? sender = null, RoutedEventArgs? e = null)
    {
        var exe = Package.IsStore ? Package.Alias : Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Sundial.exe");
        bool changes = McpChanges.IsChecked == true;
        McpCodeCopy.Tag = McpCode.Text = McpSetup(exe, changes, json: false);
        McpJsonCopy.Tag = McpJson.Text = McpSetup(exe, changes, json: true);
        McpCodeCopy.Content = McpJsonCopy.Content = "Copy";
    }

    async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string text } button || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(text); button.Content = "Copied"; }
        catch (Exception) { button.Content = "Try again"; } // another program is holding the clipboard
    }

    public void Load()
    {
        _loading = true;
        var s = Data.Settings();
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
            Startup.IsChecked = run?.GetValue("Sundial") != null;

        var idle = s.GetValueOrDefault("idle_minutes", "5");
        foreach (var c in Idle.Children) c.Classes.Set("on", (c as Button)?.Tag as string == idle);
        foreach (var c in Themes.Children) c.Classes.Set("on", (c as Button)?.Tag as string == App.Theme);
        var keep = s.GetValueOrDefault("history_days", "90");
        foreach (var c in History.Children) c.Classes.Set("on", (c as Button)?.Tag as string == keep);
        Websites.IsChecked = Package.Allows(s, "websites");
        Ai.IsChecked = Package.Allows(s, "ai");
        ShowOverlay(s.GetValueOrDefault("overlay", "games"), s.GetValueOrDefault("overlay.corner", "topright"));
        _loading = false;
    }

    void ShowOverlay(string mode, string corner)
    {
        foreach (var c in OverlayMode.Children) c.Classes.Set("on", (c as Button)?.Tag as string == mode);
        foreach (var c in OverlayCorner.Children) c.Classes.Set("on", (c as Button)?.Tag as string == corner);
        OverlayCornerRow.IsVisible = mode != "off";
    }

    void OnOverlay(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode } || !Save("overlay", mode)) return;
        Agent.Reload(); // show or hide it now
        ShowOverlay(mode, Data.Settings().GetValueOrDefault("overlay.corner", "topright"));
    }

    void OnOverlayCorner(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string corner } || !Save("overlay.corner", corner)) return;
        Agent.Reload();
        foreach (var c in OverlayCorner.Children) c.Classes.Set("on", c == sender);
    }

    void OnStartup(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SetStartup(Startup.IsChecked == true);
    }

    void OnWebsites(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (Save("websites", Websites.IsChecked == true ? "1" : "0")) Agent.Reload();
        else Load(); // not saved: show what holds
    }

    void OnAi(object? sender, RoutedEventArgs e)
    {
        if (!_loading && !Save("ai", Ai.IsChecked == true ? "1" : "0")) Load();
    }

    void OnPrivacy(object? sender, RoutedEventArgs e) => OpenPrivacy();
    public static void OpenPrivacy() =>
        Process.Start(new ProcessStartInfo("https://github.com/AbdAlrahman-Sec/sundial/blob/main/PRIVACY.md") { UseShellExecute = true })?.Dispose();

    void OnStartupWindows(object? sender, RoutedEventArgs e) => StartupPage.OpenWindowsSettings();

    public static void SetStartup(bool on)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) run.SetValue("Sundial", $"\"{AgentExe}\"");
        else run.DeleteValue("Sundial", throwOnMissingValue: false);
    }

    void OnIdle(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string minutes } && Save("idle_minutes", minutes))
            foreach (var c in Idle.Children) c.Classes.Set("on", c == sender);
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

    // The address GitHub sends "latest" on to ends in the newest release's tag, like .../releases/tag/v0.5.0.
    // The version there if it is newer than this one; null if not, or if the address isn't a release's.
    public static Version? Newer(string? address, Version mine) =>
        address?.Split("/releases/tag/v") is [_, var tag] && Version.TryParse(tag, out var v) && v.Build >= 0
            && new Version(v.Major, v.Minor, v.Build) > new Version(mine.Major, mine.Minor, mine.Build) ? v : null;

    // Only on a click: nothing here runs on its own. A second click, once a newer version is known, opens its page.
    async void OnUpdate(object? sender, RoutedEventArgs e)
    {
        if (_newer) { Process.Start(new ProcessStartInfo(Latest) { UseShellExecute = true })?.Dispose(); return; }
        UpdateButton.IsEnabled = false;
        UpdateText.Text = "Checking…";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Sundial");
            using var reply = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, Latest));
            var address = reply.RequestMessage?.RequestUri?.AbsoluteUri;
            if (!reply.IsSuccessStatusCode || address?.Contains("/releases/tag/v") != true) UpdateText.Text = "GitHub didn't answer as expected. Try again later.";
            else if (Newer(address, Mine) is { } v)
            {
                _newer = true;
                UpdateText.Text = $"Version {v.ToString(3)} is available. Your data is kept when you update.";
                UpdateButton.Content = "Open download page";
            }
            else UpdateText.Text = "You have the latest version.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { UpdateText.Text = "Couldn't reach GitHub. Check your connection and try again."; }
        UpdateButton.IsEnabled = true;
    }

    internal static bool Save(string key, string value)
    {
        try { Data.SetSetting(key, value); return true; }
        catch (SqliteException) { return false; } // agent busy writing for over 5 s: try again later
    }
}
