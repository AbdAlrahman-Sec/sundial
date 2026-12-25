using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Sundial.App;

public sealed record SysRow(string Name, string Detail, Bitmap? Icon, string Mono, string Cpu, string CpuPeak, string Mem, string MemPeak, string Gpu, string GpuPeak,
    double Bar, Thickness Separator, string Exe = "", bool CanQuit = false);
public sealed record TempRow(string Name, string Kind, string Value, IBrush? ValueBrush, string Note,
    IReadOnlyList<(TimeSpan At, double Value)> Line, bool ShowLine, Thickness Separator);
public sealed record SystemView(string Subtitle, List<Fact> Facts, bool ShowLines, List<SysRow> Rows, bool HasRows, string Empty,
    List<TempRow> Temps, bool HasTemps, bool NoCpuTemp);

public sealed record BatteryRow(string Name, string Detail, Bitmap? Icon, string Mono, double Bar, string Value, Thickness Separator);
public sealed record BatteryView(List<Fact> Facts, List<BatteryRow> Rows, bool HasRows, string Note);
public sealed record SlowRow(string Title, string Detail, Geometry Icon, IBrush Color, Thickness Separator, string Name, string Exe, bool CanQuit);
public sealed record SlowView(bool Running, string Caption, string Headline, string Note, bool HasResult, List<TestStat> Stats, List<SlowRow> Findings);

// The machine and every program on it: CPU, memory and GPU over today or the last 7 days, from the agent's samples.
public partial class SystemPage : UserControl
{
    const int MaxRows = 40;
    string _range = "today", _sort = "mem";

    public SystemPage()
    {
        InitializeComponent();
        Mark();
        ShowSlow(null);
    }

    public void Load()
    {
        bool today = _range == "today";
        var to = DateTime.Today.AddDays(1);
        var from = today ? DateTime.Today : DateTime.Today.AddDays(-6);
        var sys = Data.System(from, to);
        var (programs, samples) = Data.Programs(from, to);

        if (today)
        {
            CpuLine.Show(sys.Points.Select(p => (p.At, p.Cpu)).ToList());
            MemLine.Show(sys.Points.Select(p => (p.At, p.Mem)).ToList());
            GpuLine.Show(sys.Points.Where(p => p.Gpu != null).Select(p => (p.At, p.Gpu!.Value)).ToList());
        }

        double Key(ProgramUse p) => _sort switch { "cpu" => p.CpuAvg, "gpu" => p.GpuAvg, _ => p.MemAvg };
        // Tiny background helpers stay out of the list.
        var shown = programs.Where(p => p.CpuAvg >= 0.0005 || p.MemAvg >= 30 << 20 || p.GpuAvg >= 0.0005)
            .OrderByDescending(Key).ThenByDescending(p => p.MemAvg).Take(MaxRows).ToList();
        double max = shown.Select(Key).DefaultIfEmpty(1).Max();
        if (max <= 0) max = 1;
        var running = Quit.Running();
        var rows = shown.Select((p, i) => new SysRow(p.Name,
            p.IsWindows ? "Part of Windows" : p.Exe, Ui.Icon(p.IconFile), Ui.Mono(p.Name),
            Pct(p.CpuAvg), Pct(p.CpuPeak), Bytes(p.MemAvg), Bytes(p.MemPeak), Pct(p.GpuAvg), Pct(p.GpuPeak),
            Key(p) / max, new Thickness(0, i == 0 ? 0 : 0.5, 0, 0), p.Exe,
            !p.IsWindows && running.Contains(Path.GetFileNameWithoutExtension(p.Exe)) && !NeverQuit.Contains(p.Exe))).ToList();

        string Sum(SysSummary? s) => s is { } v ? $"{v.Average * 100:0}% · peak {v.Peak * 100:0}%" : "–";
        // The heaviest app on what the list is sorted by.
        var heaviest = programs.Where(p => !p.IsWindows && Key(p) > 0).MaxBy(Key);
        var (label, value) = _sort switch
        {
            "cpu" => ("Most CPU", heaviest is { } c ? $"{c.Name} · {Pct(c.CpuAvg)}" : "–"),
            "gpu" => ("Most GPU", heaviest is { } g ? $"{g.Name} · {Pct(g.GpuAvg)}" : "–"),
            _ => ("Most memory", heaviest is { } m ? $"{m.Name} · {Bytes(m.MemAvg)}" : "–"),
        };
        var facts = new List<(string, string)> { ("CPU", Sum(sys.Cpu)), ("Memory", Sum(sys.Mem)), ("GPU", Sum(sys.Gpu)), (label, value) };

        // Today: the latest reading (if fresh) and the day's line; 7 days: the average. Lines run 20-100 °C.
        var temps = Data.Temps(from, to).Select((t, i) =>
        {
            bool fresh = DateTime.Now - t.LatestAt < TimeSpan.FromMinutes(2);
            double shown = today ? t.Latest : t.Summary.Average;
            bool hot = today && fresh && t.Latest >= t.Kind switch { "cpu" => 90, "gpu" => 85, _ => 70 };
            return new TempRow(t.Name, t.Kind switch { "cpu" => "Processor · from LibreHardwareMonitor", "gpu" => "Graphics card", _ => "Drive" },
                today && !fresh ? "–" : $"{shown:0}°C", Resource(hot ? "Alert" : "Text"),
                $"{(today ? "Avg" : "7-day avg")} {t.Summary.Average:0}° · peak {t.Summary.Peak:0}° at {(today ? t.Summary.PeakAt.ToString("HH:mm") : t.Summary.PeakAt.ToString("ddd HH:mm"))}",
                t.Points.Select(p => (p.At, (p.C - 20) / 80)).ToList(), today, new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        var recorded = TimeSpan.FromSeconds(samples * 30.0);
        var subtitle = samples == 0 ? "Nothing recorded yet" : $"Recorded {Ui.Format(recorded)} {(today ? "today" : "in the last 7 days")}";
        DataContext = new SystemView(subtitle, facts.Select((f, i) => new Fact(f.Item1, f.Item2, new Thickness(i == 0 ? 0 : 0.5, 0, 0, 0))).ToList(),
            today, rows, rows.Count > 0,
            "Nothing recorded yet. Sundial saves each program's CPU and memory every 30 seconds while it runs.",
            temps, temps.Count > 0, !temps.Any(t => t.Kind.StartsWith("Processor")));
        ShowBattery(from, to, today);
    }

    BatteryHealth? _health;
    bool _healthRead;

    // Shown on a PC with a battery, or with a battery's history.
    void ShowBattery(DateTime from, DateTime to, bool today)
    {
        var now = Battery.Read();
        var (charge, sessions) = Data.BatteryHistory(from, to);
        BatteryCard.IsVisible = now != null || charge.Count > 0;
        if (!BatteryCard.IsVisible) return;
        if (now != null && !_healthRead) (_health, _healthRead) = (BatteryUse.Health(), true); // changes over months: once per window is enough
        BatteryCard.DataContext = BatteryViewOf(now, _health, BatteryUse.Split(charge, sessions), today);
    }

    static BatteryView BatteryViewOf(Battery.Now? now, BatteryHealth? health, (double Total, double Away, List<BatteryApp> Apps) use, bool today)
    {
        var state = now is not { } n ? "–" : n.Plugged ? $"{n.Percent}% · plugged in" : n.Left is { } left ? $"{n.Percent}% · {Ui.Format(left)} left" : $"{n.Percent}% · on battery";
        (string, string)[] facts = [("Charge now", state), ("Health", BatteryUse.HealthText(health)), (today ? "Used today" : "Used in 7 days", $"{use.Total:0}%"), ("While you were away", $"{use.Away:0}%")];
        var apps = use.Apps.Where(a => a.Percent >= 0.5).Take(8).ToList();
        return new(facts.Select((f, i) => new Fact(f.Item1, f.Item2, new Thickness(i == 0 ? 0 : 0.5, 0, 0, 0))).ToList(),
            apps.Select((a, i) => new BatteryRow(a.Name, $"{Ui.Format(a.Time)} in front on battery", Ui.Icon(a.Icon), Ui.Mono(a.Name), a.Percent / apps[0].Percent, $"{a.Percent:0}%", new Thickness(0, i == 0 ? 0 : 0.5, 0, 0))).ToList(),
            apps.Count > 0,
            apps.Count > 0 ? "How far the battery dropped while each app was in front. Programs in the background and the screen drain it too, so read it as a guide."
                : "Which apps were in front while the battery drained shows up here once you've used the PC unplugged.");
    }

    bool _checking;

    async void OnSlow(object? sender, RoutedEventArgs e) => await CheckSlow();

    async Task CheckSlow()
    {
        if (_checking) return;
        _checking = true;
        SlowCard.DataContext = new SlowView(true, "CHECKING", "Watching your PC for a few seconds", "Leave the slow app open, so Sundial can catch it.", false, [], []);
        SlowCheck? result = null;
        string? problem = null;
        try { result = await Slow.RunAsync(); }
        catch (Exception x) { problem = $"The check stopped: {x.Message}"; } // called from async void: an escaped exception would close the app
        _checking = false;
        ShowSlow(result, problem);
    }

    void ShowSlow(SlowCheck? c, string? problem = null)
    {
        if (c == null)
        {
            SlowCard.DataContext = new SlowView(false, "CHECK", "Is your PC slow right now?",
                problem ?? "Watches the processor, memory, disk, graphics card and heat for a few seconds, then says what is holding it back.", false, [], []);
            return;
        }
        var (verdict, found) = Slow.Judge(c);
        string Top(Func<SlowApp, double> by, double least) => c.Apps.MaxBy(by) is { } a && by(a) >= least ? $"most: {a.Name}" : "nothing heavy";
        List<TestStat> stats = [
            new("PROCESSOR", $"{c.Cpu * 100:0}%", Top(a => a.Cpu, 0.05)),
            new("MEMORY", $"{c.MemUsed / c.MemTotal * 100:0}%", $"{c.MemUsed:0.0} of {c.MemTotal:0} GB"),
            new("DISK", c.DiskBusy is { } d ? $"{d * 100:0}%" : "–", c.DiskBusy == null ? "can't be read" : "of the time busy"),
            new("GRAPHICS CARD", c.Gpu is { } g ? $"{g * 100:0}%" : "–", c.Gpu == null ? "can't be read" : Top(a => a.Gpu, 0.05)),
        ];
        var running = Quit.Running();
        SlowCard.DataContext = new SlowView(false, $"CHECKED AT {DateTime.Now:HH:mm}", verdict, "This is what Sundial saw in those few seconds. Check again whenever it feels slow.", true, stats,
            found.Select((f, i) => new SlowRow(f.Title, f.Detail, TestPage.Icon(f.Level), TestPage.Color(this, f.Level), new Thickness(0, i == 0 ? 0 : 0.5, 0, 0),
                f.App?.Name ?? "", f.App?.Exe ?? "",
                f.App is { IsWindows: false } a && !NeverQuit.Contains(a.Exe) && running.Contains(Path.GetFileNameWithoutExtension(a.Exe)))).ToList());
    }

    // Sundial itself and the Windows shell are never offered: quitting them breaks the tray or the desktop.
    static readonly HashSet<string> NeverQuit = new(StringComparer.OrdinalIgnoreCase) { "Sundial.exe", "Sundial.Agent.exe", "explorer.exe" };

    // Quit asks the program to close its windows, as if you clicked their X, so it can save or ask first.
    // Only if it is still running after that does force quit end it outright.
    void OnQuit(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        (string Name, string Exe) row;
        switch (button.DataContext)
        {
            case SysRow s: row = (s.Name, s.Exe); break;
            case SlowRow s: row = (s.Name, s.Exe); break;
            default: return;
        }
        bool fromCheck = button.DataContext is SlowRow;
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var panel = new StackPanel { Width = 280, Spacing = 10 };
        flyout.Content = panel;

        void Stage(string title, string detail, string? action, Func<Task>? onAction)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Classes = { "flat" }, Content = action == null ? "OK" : "Cancel" };
            cancel.Click += (_, _) => flyout.Hide();
            buttons.Children.Add(cancel);
            if (action != null)
            {
                var go = new Button { Classes = { "primary" }, Content = action };
                go.Click += async (_, _) => { go.IsEnabled = false; await onAction!(); };
                buttons.Children.Add(go);
            }
            panel.Children.Clear();
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
            panel.Children.Add(buttons);
        }

        void Done()
        {
            flyout.Hide();
            Load();
            if (fromCheck) _ = CheckSlow(); // the answer named a program that is gone now
        }

        async Task Force()
        {
            if (await Quit.ForceAsync(row.Exe) == Quit.Result.Denied)
                Stage($"Sundial can't quit {row.Name}", "It runs as administrator. Close it from the app itself or from Task Manager.", null, null);
            else Done();
        }

        async Task Ask()
        {
            Stage($"Closing {row.Name}…", "Waiting for it to close. It may ask you to save first.", null, null);
            var result = await Quit.AskAsync(row.Exe, TimeSpan.FromSeconds(5));
            if (result == Quit.Result.Gone) { Done(); return; }
            Stage($"{row.Name} is still running",
                result == Quit.Result.StillRunning ? "It may be waiting for you, for example to save. Force quit ends it now, and anything unsaved in it is lost."
                    : "It has no window to close. Force quit ends it now, and anything unsaved in it is lost.",
                "Force quit", Force);
        }

        Stage($"Quit {row.Name}?", "Sundial asks it to close, as if you closed its windows, so it can save first.", "Quit", Ask);
        flyout.ShowAt(button);
    }

    IBrush? Resource(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) ? v as IBrush : null;

    static string Pct(double v) => v <= 0 ? "–" : v < 0.001 ? "<0.1%" : v < 0.1 ? $"{v * 100:0.0}%" : $"{v * 100:0}%";

    static string Bytes(double b) => b >= 1L << 30 ? $"{b / (1L << 30):0.0} GB" : $"{b / (1L << 20):0} MB";

    void OnRange(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string r }) return;
        _range = r;
        Mark();
        Load();
    }

    void OnSort(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string s }) return;
        _sort = s;
        Mark();
        Load();
    }

    void Mark()
    {
        RangeToday.Classes.Set("on", _range == "today");
        RangeWeek.Classes.Set("on", _range == "week");
        SortCpu.Classes.Set("on", _sort == "cpu");
        SortMem.Classes.Set("on", _sort == "mem");
        SortGpu.Classes.Set("on", _sort == "gpu");
        Classes.Set("by-gpu", _sort == "gpu");
        Classes.Set("by-cpu", _sort == "cpu");
        Classes.Set("by-mem", _sort == "mem");
    }
}
