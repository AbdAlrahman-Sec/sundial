using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Sundial.App;

public partial class App : Application
{
    // After the last window is gone the process stays warm this long, so the next tray click is instant.
    static readonly TimeSpan StayWarm = TimeSpan.FromSeconds(30);

    static string SettingsFile => Path.Combine(Data.Dir, "theme.txt");
    static IClassicDesktopStyleApplicationLifetime? _desktop;
    static MainWindow? _main;
    static PopupWindow? _popupWindow;
    static WarnWindow? _warnWindow;
    static DateTime _lastUse = DateTime.UtcNow;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        SetTheme(File.Exists(SettingsFile) ? File.ReadAllText(SettingsFile).Trim() : "system", save: false);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            if (Program.StartWithWarn) ShowWarn(); else if (Program.StartWithPopup) ShowPopup(); else ShowDashboard();
            Program.Listen();
            new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Background, (_, _) => ExitIfIdle()).Start();
        }
        base.OnFrameworkInitializationCompleted();
    }

    public static void ShowDashboard()
    {
        _popupWindow?.HidePopup();
        if (_main == null)
        {
            _main = new MainWindow();
            _main.Closed += (_, _) => { _main = null; Touch(); };
            _main.Show();
        }
        else if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public static void ShowPopup()
    {
        if (_popupWindow == null)
        {
            _popupWindow = new PopupWindow();
            _popupWindow.Closed += (_, _) => _popupWindow = null; // e.g. Alt+F4
        }
        _popupWindow.Toggle();
    }

    // Asked by the agent when a blocking app's time runs out.
    public static void ShowWarn()
    {
        _warnWindow?.Close();
        _warnWindow = WarnWindow.FromAgent();
        if (_warnWindow == null) return;
        _warnWindow.Closed += (_, _) => { _warnWindow = null; Touch(); };
        _warnWindow.Show();
    }

    // Stops tracking (the agent saves its last minute first) and closes the UI.
    public static void QuitAll()
    {
        Agent.Quit();
        _desktop?.Shutdown();
    }

    public static void Touch() => _lastUse = DateTime.UtcNow;

    static void ExitIfIdle()
    {
        bool inUse = _main != null || _popupWindow?.IsVisible == true || _warnWindow != null;
        if (inUse) Touch();
        else if (DateTime.UtcNow - _lastUse > StayWarm) _desktop?.Shutdown();
    }

    public static string Theme { get; private set; } = "system";

    public static void SetTheme(string theme, bool save = true)
    {
        Theme = theme is "light" or "dark" ? theme : "system";
        Current!.RequestedThemeVariant = Theme switch { "light" => ThemeVariant.Light, "dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
        if (save)
        {
            Directory.CreateDirectory(Data.Dir);
            File.WriteAllText(SettingsFile, Theme);
        }
    }
}
