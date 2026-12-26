using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Sundial.App;

public sealed record PopupApp(string Name, string Time, Bitmap? Icon, string Mono, double Used, double Limit, bool IsOver, Thickness Separator);
public sealed record LimitItem(string Name, string Text, bool IsOver);
public sealed record PopupView(string Total, bool Paused, List<HourBar> Hours, List<PopupApp> Apps, bool HasApps,
    List<LimitItem> Limits, bool HasLimits, string PauseLabel, bool AgentRunning);

// The small window above the tray: today at a glance. Hides when it loses focus, like a Windows flyout.
public partial class PopupWindow : Window
{
    readonly SystemStats _stats = new();
    readonly DispatcherTimer _live;
    DateTime _hiddenAt;

    public PopupWindow()
    {
        InitializeComponent();
        Ui.HideUntilDrawn(this);
        _live = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Sample());
        Deactivated += (_, _) => HidePopup();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) HidePopup(); };
    }

    public void Toggle()
    {
        if (IsVisible) { HidePopup(); return; }
        // Clicking the tray icon while open first takes focus away (which hides us), then asks to show: treat as "close".
        if (DateTime.UtcNow - _hiddenAt < TimeSpan.FromMilliseconds(400)) return;

        Load();
        Sample();
        Opacity = 0; // placed after layout, then faded in
        Show();
        Activate();
        Dispatcher.UIThread.Post(Place, DispatcherPriority.Loaded);
        DispatcherTimer.RunOnce(() => { if (IsVisible) Load(); }, TimeSpan.FromMilliseconds(400)); // the agent saves on the focus switch that opened us
        _live.Start();
    }

    public void HidePopup()
    {
        if (!IsVisible) return;
        _hiddenAt = DateTime.UtcNow;
        _live.Stop();
        Hide();
        App.Touch();
    }

    // Bottom-right of the screen the cursor is on, just above the taskbar.
    void Place()
    {
        GetCursorPos(out var c);
        var screen = Screens.ScreenFromPoint(new PixelPoint(c.X, c.Y)) ?? Screens.Primary;
        if (screen != null)
        {
            var wa = screen.WorkingArea;
            double s = screen.Scaling;
            var size = new PixelSize((int)(Bounds.Width * s), (int)(Bounds.Height * s));
            int gap = (int)(12 * s);
            Position = new PixelPoint(wa.Right - size.Width - gap, wa.Bottom - size.Height - gap);
        }
        Opacity = 1;
    }

    void Load()
    {
        var d = Data.Load(DateTime.Today);
        var top = d.Apps.Take(5).ToList();
        var max = top.Select(a => Math.Max(a.Time.TotalMinutes, a.LimitMinutes ?? 0)).DefaultIfEmpty(1).Max();

        var apps = top.Select((a, i) =>
        {
            double? lim = a.LimitMinutes;
            return new PopupApp(a.Name, Ui.Format(a.Time), Ui.Icon(a.IconFile), Ui.Mono(a.Name),
                a.Time.TotalMinutes / max, lim is { } l ? l / max : -1, lim is { } o && a.Time.TotalMinutes > o,
                new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        var limits = d.Apps.Where(a => a.LimitMinutes != null).Select(a =>
        {
            var limit = TimeSpan.FromMinutes(a.LimitMinutes!.Value);
            return new LimitItem(a.Name, $"{Ui.Format(a.Time)}/{Ui.Format(limit)}", a.Time > limit);
        }).ToList();

        var hours = d.HourMinutes.Select((m, h) => new HourBar(Math.Min(m, 60) / 60 * 38, "")).ToList();
        var paused = Agent.IsPaused();
        DataContext = new PopupView(Ui.Format(d.Total), paused == true, hours, apps, apps.Count > 0, limits, limits.Count > 0,
            paused switch { true => "Resume tracking", false => "Pause tracking", null => "Tracking is off" }, paused != null);
    }

    void Sample()
    {
        var cpu = _stats.Cpu();
        CpuBar.Used = cpu; CpuText.Text = $"{cpu * 100:0}%";
        var (used, total) = _stats.Memory();
        RamBar.Used = used / total; RamText.Text = $"{used / total * 100:0}%";
        var gpu = _stats.Gpu();
        GpuBar.Used = gpu ?? 0; GpuText.Text = gpu is { } g ? $"{g * 100:0}%" : "n/a";
    }

    void OnPause(object? sender, RoutedEventArgs e)
    {
        Agent.TogglePause();
        Load();
    }

    void OnOpen(object? sender, RoutedEventArgs e) => App.ShowDashboard();

    void OnFolder(object? sender, RoutedEventArgs e)
    {
        HidePopup();
        System.Diagnostics.Process.Start("explorer.exe", Data.Dir)?.Dispose();
    }

    void OnQuit(object? sender, RoutedEventArgs e) => App.QuitAll();

    protected override void OnClosed(EventArgs e)
    {
        _live.Stop();
        _stats.Dispose();
        base.OnClosed(e);
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
}
