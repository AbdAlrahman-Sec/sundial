using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Sundial.App;

// What kind of time an app or site is. Defaults below; the Apps page can change any of them (saved in the categories table).
public static class Categories
{
    public static readonly (string Name, IBrush Color)[] All =
    [
        ("Productivity", Brush("#4A7FD6")), ("Communication", Brush("#3FA67A")), ("Social", Brush("#D66A9B")),
        ("Entertainment", Brush("#E0823D")), ("Games", Brush("#8B6BD6")), ("Shopping", Brush("#2FA6B8")),
        ("Utilities", Brush("#6F86A6")), ("Other", Brush("#B8B8BD")),
    ];

    // Not a category: a site marked "not a website" on the Apps page. Left out of every list and split.
    public const string Hidden = "Hidden";

    static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));

    public static IBrush ColorOf(string category) => All.FirstOrDefault(c => c.Name == category).Color ?? All[^1].Color;

    // By exe name (without .exe) or by the name Sundial shows.
    static readonly Dictionary<string, string> Apps = new(StringComparer.OrdinalIgnoreCase);

    static Categories()
    {
        void Add(string category, params string[] names) { foreach (var n in names) Apps[n] = category; }
        Add("Productivity", "code", "Visual Studio Code", "devenv", "rider64", "idea64", "pycharm64", "webstorm64", "clion64", "goland64",
            "cursor", "zed", "sublime_text", "notepad++", "notepad", "winword", "excel", "powerpnt", "onenote", "obsidian", "notion",
            "figma", "claude", "chatgpt", "windowsterminal", "wt", "powershell", "pwsh", "cmd", "acrobat", "acrord32", "sumatrapdf",
            "githubdesktop", "postman", "burpsuite", "Burp Suite", "docker desktop", "blender", "photoshop", "illustrator", "afterfx", "premiere pro", "obs64");
        Add("Communication", "whatsapp", "whatsapp.root", "telegram", "discord", "slack", "teams", "ms-teams", "outlook", "olk",
            "thunderbird", "zoom", "signal", "skype", "messenger", "hxoutlook");
        Add("Entertainment", "spotify", "vlc", "netflix", "mpc-hc64", "mpc-hc", "wmplayer", "music.ui", "video.ui", "potplayermini64",
            "mpv", "applemusic", "itunes", "twitch");
        Add("Games", "steam", "steamwebhelper", "epicgameslauncher", "battle.net", "riotclientservices", "leagueclient", "minecraft",
            "minecraftlauncher", "xboxapp", "gamebar", "ubisoftconnect", "eadesktop", "galaxyclient");
        Add("Utilities", "explorer", "taskmgr", "systemsettings", "mmc", "control", "calc", "calculatorapp", "snippingtool",
            "searchhost", "startmenuexperiencehost", "shellexperiencehost", "regedit", "7zfm", "winrar", "everything", "powertoys",
            "lockapp", "screenclippinghost", "msiexec", "setup", "Microsoft Store");
    }

    public static string ForApp(string path, string name, IReadOnlyDictionary<string, string> overrides)
    {
        if (overrides.TryGetValue(AppKey(path), out var set)) return set;
        if (path.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\Epic Games\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Riot Games\", StringComparison.OrdinalIgnoreCase)) return "Games";
        return Apps.GetValueOrDefault(Path.GetFileNameWithoutExtension(path)) ?? Apps.GetValueOrDefault(name) ?? "Other";
    }

    public static string ForSite(string site, IReadOnlyDictionary<string, string> overrides) =>
        overrides.GetValueOrDefault(SiteKey(site)) ?? Sites.CategoryOf(site) ?? "Other";

    public static string AppKey(string path) => "app:" + path.ToLowerInvariant();
    public static string SiteKey(string site) => "site:" + site.ToLowerInvariant();

    // Time per category. Browser time spent on a named site goes to that site's category; the rest stays with the browser.
    public static List<(string Name, TimeSpan Time)> Split(IEnumerable<AppUsage> apps, IEnumerable<SiteUsage> sites)
    {
        var t = new Dictionary<string, double>();
        var appList = apps.ToList();
        var siteList = sites.ToList();
        double browsers = appList.Where(a => a.IsBrowser).Sum(a => a.Time.TotalMinutes);
        double onSites = siteList.Sum(s => s.Time.TotalMinutes);
        double keep = browsers > 0 ? Math.Max(0, browsers - onSites) / browsers : 1;
        foreach (var a in appList) t[a.Category] = t.GetValueOrDefault(a.Category) + a.Time.TotalMinutes * (a.IsBrowser ? keep : 1);
        foreach (var s in siteList) t[s.Category] = t.GetValueOrDefault(s.Category) + s.Time.TotalMinutes;
        return t.Where(kv => kv.Value >= 1).OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, TimeSpan.FromMinutes(kv.Value))).ToList();
    }
}
