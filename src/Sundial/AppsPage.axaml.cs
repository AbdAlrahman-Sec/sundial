using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace Sundial.App;

public sealed record AppsRow(long Id, string Name, string Detail, bool IsOver, string Today, string Week, string All,
    Bitmap? Icon, string Mono, int? Limit, Thickness Separator);
public sealed record AppsView(string Subtitle, List<AppsRow> Apps, bool HasApps, string Empty);

// Every app Sundial has seen, so a limit can be set even on one not used today.
public partial class AppsPage : UserControl
{
    List<AppTotal> _all = [];

    public AppsPage() => InitializeComponent();

    public void Load()
    {
        _all = Data.AllApps();
        Show();
    }

    void OnSearch(object? sender, TextChangedEventArgs e) => Show();

    void Show()
    {
        var q = Search.Text?.Trim() ?? "";
        var shown = _all.Where(a => q.Length == 0 || a.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var rows = shown.Select((a, i) =>
        {
            var limit = a.LimitMinutes is { } m ? TimeSpan.FromMinutes(m) : (TimeSpan?)null;
            bool over = limit is { } l && a.Today > l;
            var used = a.LastUsed.Year < 2000 ? "Never used" : $"Last used {Ui.Ago(a.LastUsed)}";
            var detail = limit is not { } lim ? used
                : over ? $"{Ui.Format(a.Today - lim)} over the {Ui.Format(lim)} limit"
                : $"Limit {Ui.Format(lim)} · {used}";
            return new AppsRow(a.Id, a.Name, detail, over, Dash(a.Today), Dash(a.Week), Dash(a.All),
                Ui.Icon(a.IconFile), Ui.Mono(a.Name), a.LimitMinutes, new Thickness(0, i == 0 ? 0 : 0.5, 0, 0));
        }).ToList();

        int limited = _all.Count(a => a.LimitMinutes != null);
        var subtitle = $"{_all.Count} tracked" + (limited > 0 ? $" · {limited} with a daily limit" : "");
        var empty = _all.Count == 0 ? "Nothing tracked yet." : $"No app matches “{q}”.";
        DataContext = new AppsView(subtitle, rows, rows.Count > 0, empty);
    }

    static string Dash(TimeSpan t) => t < TimeSpan.FromMinutes(1) ? "–" : Ui.Format(t);
}
