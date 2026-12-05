using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace Sundial.App;

public partial class App : Application
{
    static string SettingsFile => Path.Combine(Data.Dir, "theme.txt");

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        SetTheme(File.Exists(SettingsFile) ? File.ReadAllText(SettingsFile).Trim() : "system", save: false);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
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
