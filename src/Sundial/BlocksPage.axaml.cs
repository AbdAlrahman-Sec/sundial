using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Microsoft.Data.Sqlite;

namespace Sundial.App;

public sealed record BlockRow(long Id, string Name, string Detail, bool Paused, int Minutes, Bitmap? Icon, string Mono, Thickness Separator);
public sealed record BlocksView(string Subtitle, List<BlockRow> Blocked, bool HasBlocked, List<BlockRow> Blocking, bool HasBlocking);

// Apps whose limit blocks them: the ones blocked right now, with a way out, and every app set to block.
public partial class BlocksPage : UserControl
{
    // "Open Limits": asks the window to show a page.
    public event Action<string>? Open;

    public BlocksPage() => InitializeComponent();

    public void Load()
    {
        var blocking = Data.Blocking();
        var nowUtc = DateTime.UtcNow;
        var apps = Data.AllApps().Where(a => blocking.ContainsKey(a.Id) && a.LimitMinutes != null)
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();

        var blocked = new List<BlockRow>();
        var all = new List<BlockRow>();
        foreach (var a in apps)
        {
            var limit = TimeSpan.FromMinutes(a.LimitMinutes!.Value);
            bool up = a.Today >= limit, paused = blocking[a.Id] > nowUtc;
            if (up)
                blocked.Add(new BlockRow(a.Id, a.Name,
                    paused ? $"Unblocked until {blocking[a.Id].ToLocalTime():HH:mm}" : $"Blocked for today · {Ui.Format(a.Today)} of {Ui.Format(limit)}",
                    paused, a.LimitMinutes.Value, Ui.Icon(a.IconFile), Ui.Mono(a.Name), Sep(blocked.Count)));
            all.Add(new BlockRow(a.Id, a.Name,
                up ? (paused ? $"Unblocked until {blocking[a.Id].ToLocalTime():HH:mm}" : "Blocked until tomorrow") : $"Blocks in {Ui.Format(limit - a.Today)} · {Ui.Format(a.Today)} used today",
                paused, a.LimitMinutes.Value, Ui.Icon(a.IconFile), Ui.Mono(a.Name), Sep(all.Count)));
        }

        int now = blocked.Count(b => !b.Paused);
        var subtitle = apps.Count == 0 ? "No app blocks yet"
            : now > 0 ? $"{now} blocked now · {apps.Count} set to block"
            : $"Nothing blocked now · {apps.Count} set to block";
        DataContext = new BlocksView(subtitle, blocked, blocked.Count > 0, all, all.Count > 0);
    }

    static Thickness Sep(int i) => new(0, i == 0 ? 0 : 0.5, 0, 0);

    void OnMoreTime(object? sender, RoutedEventArgs e) => Pause(sender, DateTime.UtcNow.AddMinutes(15));
    void OnUnblockToday(object? sender, RoutedEventArgs e) => Pause(sender, DateTime.Today.AddDays(1).ToUniversalTime());
    void OnBlockAgain(object? sender, RoutedEventArgs e) => Pause(sender, null);

    void Pause(object? sender, DateTime? untilUtc)
    {
        if (sender is Button { DataContext: BlockRow row }) Try(() => Data.Unblock(row.Id, untilUtc));
    }

    // Off: the limit stays, it only notifies.
    void OnBlockSwitch(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch { IsChecked: false, DataContext: BlockRow row }) Try(() => Data.SetLimit(row.Id, row.Minutes, block: false));
    }

    void OnOpenLimits(object? sender, RoutedEventArgs e) => Open?.Invoke("limits");

    void Try(Action write)
    {
        try { write(); }
        catch (SqliteException) { } // agent busy writing for over 5 s: nothing saved, the page shows what is stored
        Load();
    }
}
