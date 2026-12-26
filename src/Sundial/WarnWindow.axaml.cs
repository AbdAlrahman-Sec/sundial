using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;

namespace Sundial.App;

// Shown by the agent when a blocking app's time runs out: a countdown to the block, and a way to get 15 more minutes.
public partial class WarnWindow : Window
{
    readonly long _appId;
    readonly string _name = "";
    readonly DateTime _blockAtUtc;
    readonly DateTime? _hoursEnd; // blocked for set hours until then; null: the daily time is used up
    readonly DispatcherTimer _tick;

    public WarnWindow() { InitializeComponent(); _tick = new DispatcherTimer(); } // for the designer

    WarnWindow(AppTotal app, DateTime blockAtUtc)
    {
        InitializeComponent();
        Ui.HideUntilDrawn(this);
        _appId = app.Id;
        _name = app.Name;
        _blockAtUtc = blockAtUtc;
        bool usedUp = app.LimitMinutes is { } m && app.Today.TotalMinutes >= m - 2 && Data.Limit(app.Id)?.Block == true; // saved once a minute, so it can trail a little
        if (!usedUp && Data.BlockHours().GetValueOrDefault(app.Id) is { } h) _hoursEnd = LimitPlan.BlockedUntil(DateTime.Now, h.From, h.To, h.Days);
        AppIcon.Source = Ui.Icon(app.IconFile);
        Mono.Text = AppIcon.Source == null ? Ui.Mono(app.Name) : "";
        _tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => Update());
        Update();
        Opened += (_, _) => _tick.Start();
        Closed += (_, _) => _tick.Stop();
    }

    // The agent's request ("app id \t block time in Unix ms" in settings); null if it is stale or the app is gone.
    public static WarnWindow? FromAgent()
    {
        var parts = Data.Settings().GetValueOrDefault("block_warn")?.Split('\t');
        if (parts is not [var id, var ms] || !long.TryParse(id, out var appId) || !long.TryParse(ms, out var at)) return null;
        var blockAt = DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime;
        if (DateTime.UtcNow - blockAt > TimeSpan.FromMinutes(1)) return null;
        return Data.AllApps().FirstOrDefault(a => a.Id == appId) is { } app ? new WarnWindow(app, blockAt) : null;
    }

    void Update()
    {
        var left = _blockAtUtc - DateTime.UtcNow;
        if (left > TimeSpan.Zero)
        {
            Heading.Text = $"{_name} will be blocked in {(int)left.TotalMinutes}:{left.Seconds:00}";
            Detail.Text = $"{(_hoursEnd is { } e ? $"You blocked it until {e:HH:mm}" : "Your time is up for today")}. Save your work now, or take 15 more minutes.";
        }
        else
        {
            Heading.Text = _hoursEnd is { } e ? $"{_name} is blocked until {e:HH:mm}" : $"{_name} is blocked for today";
            Detail.Text = $"{(_hoursEnd != null ? "You set these hours" : "Your time is up")}. Need to finish something? Take 15 more minutes.";
        }
    }

    void OnOk(object? sender, RoutedEventArgs e) => Close();

    void OnMore(object? sender, RoutedEventArgs e)
    {
        try { Data.Unblock(_appId, DateTime.UtcNow.AddMinutes(15)); }
        catch (SqliteException) { return; } // agent busy writing: not saved, so stay open for another try
        Close();
    }
}
