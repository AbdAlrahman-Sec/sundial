using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace Sundial.App;

public sealed record StartupRow(StartupEntry Entry, string Name, string Detail, Bitmap? Icon, string Mono, bool On, bool CanChange, string? Tip, Thickness Separator);
public sealed record StartupView(string Subtitle, List<StartupRow> Rows, bool IsEmpty, string? Problem);

// Every program that opens with Windows, with a switch. Read when the page opens; nothing runs in the background for it.
public partial class StartupPage : UserControl
{
    bool _loading;
    string? _problem;

    public StartupPage()
    {
        InitializeComponent();
        if (Package.IsStore) Note.Text = "To turn one off or on, use Windows Settings. Apps from the Microsoft Store are listed only there.";
    }

    public async void Load()
    {
        List<StartupRow> rows = [];
        string? problem = _problem;
        try
        {
            var found = await Task.Run(() =>
            {
                var icons = Data.AllApps().GroupBy(a => a.Key).ToDictionary(g => g.Key, g => (string?)g.First().IconFile);
                return Startup.Read().Where(e => !IsSundial(e)).Select(e =>
                {
                    var (name, maker) = Startup.Describe(e);
                    bool gone = e.Exe is { } exe && Path.IsPathRooted(exe) && !File.Exists(exe);
                    return (e, name, maker, gone, icon: e.Exe is { } x ? icons.GetValueOrDefault(Categories.AppKey(x)) : null);
                }).OrderByDescending(x => x.e.On).ThenBy(x => x.name, StringComparer.OrdinalIgnoreCase).ToList();
            });
            rows = found.Select((x, i) => new StartupRow(x.e, x.name,
                string.Join(" · ", new[] { x.maker, x.gone ? "Its program is no longer there" : "", x.e.Everyone ? "For everyone on this PC" : "" }.Where(s => s != "")),
                Ui.Icon(x.icon), Ui.Mono(x.name), x.e.On, !x.e.Everyone && !Package.IsStore,
                x.e.Everyone ? "Set up for everyone on this PC. Change it in Windows Settings." : Package.IsStore ? "Change it in Windows Settings." : null, new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList();
        }
        catch (Exception x) { problem = $"The list couldn't be read: {x.Message}"; } // async void: an escaped exception would close the app

        _loading = true;
        int on = rows.Count(r => r.On);
        DataContext = new StartupView(rows.Count == 0 ? "Nothing opens with Windows" : $"{on} of {rows.Count} open when you sign in", rows, rows.Count == 0, problem);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _loading = false, Avalonia.Threading.DispatcherPriority.Loaded); // the switches settle first
    }

    // Sundial's own switch is in Settings.
    static bool IsSundial(StartupEntry e) => Path.GetFileName(e.Exe ?? "").Equals("Sundial.Agent.exe", StringComparison.OrdinalIgnoreCase);

    void OnSwitch(object? sender, RoutedEventArgs e)
    {
        if (_loading || sender is not ToggleSwitch { DataContext: StartupRow row } sw || sw.IsChecked == row.On) return;
        try { Startup.Set(row.Entry, sw.IsChecked == true); _problem = null; }
        catch (Exception x) when (x is UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidOperationException)
        { _problem = $"Windows didn't let Sundial change {row.Name}."; }
        Load();
    }

    void OnWindowsSettings(object? sender, RoutedEventArgs e) => OpenWindowsSettings();
    public static void OpenWindowsSettings() =>
        Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true })?.Dispose();
}
