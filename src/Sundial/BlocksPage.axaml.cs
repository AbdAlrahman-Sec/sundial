using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Microsoft.Data.Sqlite;

namespace Sundial.App;

// Allow: what the button that lifts the block says; AllowUntil: when that ends.
public sealed record BlockRow(long Id, string Name, string Detail, bool Paused, int Minutes, Bitmap? Icon, string Mono, Thickness Separator,
    string Allow = "", DateTime AllowUntil = default, bool Varies = false);
public sealed record HoursRow(long Id, string Name, string Detail, Bitmap? Icon, string Mono, HoursSet Hours);
public sealed record BlocksView(string Subtitle, List<BlockRow> Blocked, bool HasBlocked, List<BlockRow> Blocking, bool HasBlocking, List<HoursRow> Hours);
sealed record AppPick(long Id, string Name) { public override string ToString() => Name; }

// Apps whose limit blocks them: the ones blocked right now, with a way out, and every app set to block.
public partial class BlocksPage : UserControl
{
    // "Open Limits": asks the window to show a page.
    public event Action<string>? Open;

    static readonly string[] Times = Enumerable.Range(0, 48).Select(i => LimitPlan.Clock(i * 30)).ToArray();

    public BlocksPage()
    {
        InitializeComponent();
        HoursFrom.ItemsSource = HoursTo.ItemsSource = Times;
        HoursFrom.SelectedItem = "23:00";
        HoursTo.SelectedItem = "07:00";
        HoursDays.Days = LimitPlan.EveryDay;
        HoursApp.SelectionChanged += (_, _) => CanSave();
        HoursFrom.SelectionChanged += (_, _) => CanSave();
        HoursTo.SelectionChanged += (_, _) => CanSave();
        HoursDays.Changed += CanSave;
        CanSave();
    }

    void CanSave() => HoursSave.IsEnabled = HoursApp.SelectedItem != null && HoursDays.Days != 0 && HoursFrom.SelectedIndex != HoursTo.SelectedIndex;

    public void Load()
    {
        var blocking = Data.Blocking();
        var hours = Data.BlockHours();
        DateTime now = DateTime.Now, tomorrow = DateTime.Today.AddDays(1);
        var every = Data.AllApps();
        var apps = every.Where(a => blocking.ContainsKey(a.Id) && a.LimitMinutes != null || hours.ContainsKey(a.Id))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();

        var blocked = new List<BlockRow>();
        var all = new List<BlockRow>();
        foreach (var a in apps)
        {
            var icon = Ui.Icon(a.IconFile);
            var end = hours.GetValueOrDefault(a.Id) is { } h ? LimitPlan.BlockedUntil(now, h.From, h.To, h.Days) : null;
            bool up = false;
            if (blocking.TryGetValue(a.Id, out var openUtc) && a.LimitMinutes is { } minutes)
            {
                var limit = TimeSpan.FromMinutes(minutes);
                up = a.Today >= limit;
                bool open = openUtc > DateTime.UtcNow;
                all.Add(new BlockRow(a.Id, a.Name,
                    up ? (open ? $"Unblocked until {openUtc.ToLocalTime():HH:mm}" : "Blocked until tomorrow") : $"Blocks in {Ui.Format(limit - a.Today)} · {Ui.Format(a.Today)} used today",
                    open, minutes, icon, Ui.Mono(a.Name), Sep(all.Count), Varies: a.LimitVaries));
            }
            if (!up && end == null) continue;
            var until = up && (end == null || end < tomorrow) ? tomorrow : end!.Value;
            if (hours.TryGetValue(a.Id, out var set) && set.OpenUntilUtc > openUtc) openUtc = set.OpenUntilUtc;
            bool paused = openUtc > DateTime.UtcNow;
            blocked.Add(new BlockRow(a.Id, a.Name,
                paused ? $"Unblocked until {openUtc.ToLocalTime():HH:mm}"
                    : up ? $"Blocked for today · {Ui.Format(a.Today)} of {Ui.Format(TimeSpan.FromMinutes(a.LimitMinutes!.Value))}" : $"Blocked until {end:HH:mm}",
                paused, a.LimitMinutes ?? 0, icon, Ui.Mono(a.Name), Sep(blocked.Count), until == tomorrow ? "Unblock for today" : $"Unblock until {until:HH:mm}", until));
        }
        var rows = apps.Where(a => hours.ContainsKey(a.Id)).Select(a => new HoursRow(a.Id, a.Name, HoursText(hours[a.Id]), Ui.Icon(a.IconFile), Ui.Mono(a.Name), hours[a.Id])).ToList();

        // The picker keeps its choice when the page refreshes.
        var picked = (HoursApp.SelectedItem as AppPick)?.Id;
        var picks = every.Where(a => !a.IsWindows).OrderByDescending(a => a.Week).ThenByDescending(a => a.All).Select(a => new AppPick(a.Id, a.Name)).ToList();
        if (!HoursApp.IsDropDownOpen)
        {
            HoursApp.ItemsSource = picks;
            HoursApp.SelectedItem = picks.FirstOrDefault(p => p.Id == picked);
        }

        int count = blocked.Count(b => !b.Paused);
        var subtitle = apps.Count == 0 ? "No app blocks yet"
            : count > 0 ? $"{count} blocked now · {apps.Count} set to block"
            : $"Nothing blocked now · {apps.Count} set to block";
        DataContext = new BlocksView(subtitle, blocked, blocked.Count > 0, all, all.Count > 0, rows);
    }

    static string HoursText(HoursSet h)
    {
        var days = Ui.Days(h.Days);
        return $"{LimitPlan.Clock(h.From)} to {LimitPlan.Clock(h.To)}{(h.To <= h.From ? " the next morning" : "")}, {days}";
    }

    void OnSaveHours(object? sender, RoutedEventArgs e)
    {
        if (HoursApp.SelectedItem is not AppPick app) return;
        Try(() => { Data.SetBlockHours(app.Id, HoursFrom.SelectedIndex * 30, HoursTo.SelectedIndex * 30, HoursDays.Days); HoursApp.SelectedItem = null; });
    }

    // Puts the row's hours back in the pickers; saving replaces them.
    void OnChangeHours(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HoursRow row }) return;
        HoursApp.SelectedItem = (HoursApp.ItemsSource as List<AppPick>)?.FirstOrDefault(p => p.Id == row.Id);
        HoursFrom.SelectedIndex = row.Hours.From / 30;
        HoursTo.SelectedIndex = row.Hours.To / 30;
        HoursDays.Days = row.Hours.Days;
        CanSave();
    }

    void OnRemoveHours(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HoursRow row }) Try(() => Data.RemoveBlockHours(row.Id));
    }

    static Thickness Sep(int i) => new(0, i == 0 ? 0 : 0.5, 0, 0);

    void OnMoreTime(object? sender, RoutedEventArgs e) => Pause(sender, DateTime.UtcNow.AddMinutes(15));
    void OnAllow(object? sender, RoutedEventArgs e) => Pause(sender, ((sender as Button)?.DataContext as BlockRow)?.AllowUntil.ToUniversalTime());
    void OnBlockAgain(object? sender, RoutedEventArgs e) => Pause(sender, null);

    void Pause(object? sender, DateTime? untilUtc)
    {
        if (sender is Button { DataContext: BlockRow row }) Try(() => Data.Unblock(row.Id, untilUtc));
    }

    // Off: the limit stays, it only notifies.
    void OnBlockSwitch(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch { IsChecked: false, DataContext: BlockRow row }) Try(() => Data.StopBlocking(row.Id));
    }

    void OnOpenLimits(object? sender, RoutedEventArgs e) => Open?.Invoke("limits");

    void Try(Action write)
    {
        try { write(); }
        catch (SqliteException) { } // agent busy writing for over 5 s: nothing saved, the page shows what is stored
        Load();
    }
}
