namespace Sundial;

// What kind of time an app or site is. Shared by the agent (category limits) and the dashboard (linked into both projects).
// Defaults below; any app or site can be moved on the Apps page (categories table), and users can add their own categories.
public static class CategoryRules
{
    public static readonly (string Name, string Color)[] Builtin =
    [
        ("Productivity", "#4A7FD6"), ("Communication", "#3FA67A"), ("Social", "#D66A9B"), ("Entertainment", "#E0823D"),
        ("Games", "#8B6BD6"), ("Shopping", "#2FA6B8"), ("Utilities", "#6F86A6"), ("Other", "#B8B8BD"),
    ];

    // Colors offered for a new category, apart from the built-in ones.
    public static readonly string[] Palette = ["#C9594F", "#4FA3C7", "#B07A3E", "#3E9C8C", "#A85FB5", "#7E9B3A", "#D4A72C", "#5D6BC0"];

    // Not a category: a site marked "not a website" on the Apps page. Left out of every list, split and limit.
    public const string Hidden = "Hidden";

    // By exe name (without .exe) or by the name Sundial shows.
    static readonly Dictionary<string, string> Apps = new(StringComparer.OrdinalIgnoreCase);

    static CategoryRules()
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

    // Minutes per category. Browser time spent on a named site goes to that site's category; the rest stays with the browser.
    // Hidden sites are left out by the caller, so their time stays with the browser.
    public static Dictionary<string, double> Split(IEnumerable<(string Category, double Minutes, bool IsBrowser)> apps,
        IEnumerable<(string Category, double Minutes)> sites)
    {
        var t = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var appList = apps.ToList();
        var siteList = sites.ToList();
        double browsers = appList.Where(a => a.IsBrowser).Sum(a => a.Minutes);
        double onSites = siteList.Sum(s => s.Minutes);
        double keep = browsers > 0 ? Math.Max(0, browsers - onSites) / browsers : 1;
        foreach (var a in appList) t[a.Category] = t.GetValueOrDefault(a.Category) + a.Minutes * (a.IsBrowser ? keep : 1);
        foreach (var s in siteList) t[s.Category] = t.GetValueOrDefault(s.Category) + s.Minutes;
        return t;
    }
}
