using System.Text.RegularExpressions;

namespace Sundial;

// Shared by the agent and the dashboard (linked into both projects).
// Sites come from the browser's window title; only the site name is ever kept, never the page title.
public static partial class Sites
{
    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "zen.exe", "firefox.exe", "chrome.exe", "msedge.exe", "brave.exe", "opera.exe", "opera_gx.exe", "vivaldi.exe",
        "arc.exe", "librewolf.exe", "floorp.exe", "waterfox.exe", "chromium.exe", "thorium.exe",
    };

    public static bool IsBrowser(string? exePath) => exePath != null && Browsers.Contains(Path.GetFileName(exePath));

    // Site name → category. Also the spelling shown, so "youtube" in a title reads "YouTube".
    static readonly (string Name, string Category, string[] Aliases)[] Known =
    [
        ("YouTube", "Entertainment", []), ("Netflix", "Entertainment", []), ("Twitch", "Entertainment", []),
        ("Spotify", "Entertainment", ["Spotify Web Player"]), ("Prime Video", "Entertainment", []), ("Disney+", "Entertainment", []),
        ("GitHub", "Productivity", []), ("GitLab", "Productivity", []), ("Stack Overflow", "Productivity", []),
        ("ChatGPT", "Productivity", []), ("Claude", "Productivity", []), ("Gemini", "Productivity", []),
        ("Google Docs", "Productivity", []), ("Google Sheets", "Productivity", []), ("Google Slides", "Productivity", []),
        ("Google Drive", "Productivity", []), ("Notion", "Productivity", []), ("Figma", "Productivity", []),
        ("Jira", "Productivity", []), ("Confluence", "Productivity", []), ("Trello", "Productivity", []),
        ("Google Calendar", "Productivity", []), ("Wikipedia", "Productivity", []),
        ("Gmail", "Communication", []), ("Outlook", "Communication", []), ("WhatsApp", "Communication", []),
        ("Telegram", "Communication", ["Telegram Web"]), ("Discord", "Communication", []), ("Slack", "Communication", []),
        ("Microsoft Teams", "Communication", []), ("Messenger", "Communication", []),
        ("Reddit", "Social", ["Reddit - Dive into anything"]), ("X", "Social", ["Twitter"]), ("Facebook", "Social", []),
        ("Instagram", "Social", ["Instagram photos and videos"]), ("LinkedIn", "Social", []), ("TikTok", "Social", []),
        ("Pinterest", "Social", []), ("Threads", "Social", []), ("Bluesky", "Social", []),
        ("Google Search", "Utilities", []), ("Google Maps", "Utilities", []), ("Google Translate", "Utilities", []),
        ("Amazon", "Shopping", []), ("eBay", "Shopping", []), ("AliExpress", "Shopping", []),
    ];

    static readonly string[] Separators = [" - ", " | ", " · ", " — ", " – ", " / ", " • ", " : "];
    static readonly string[] BrowserWords = ["Zen Browser", "Mozilla Firefox", "Google Chrome", "Microsoft Edge", "Brave", "Opera",
        "Vivaldi", "Arc", "LibreWolf", "Floorp", "Waterfox", "Chromium", "Thorium"];

    // "(66) waliiidr - Twitch — Zen Browser" → "Twitch". null when there is no site to name (new tab, private window, plain page title).
    public static string? FromTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        title = title.Replace("​", "").Trim(); // Edge puts a zero-width space in "Microsoft​ Edge"
        if (Regex.IsMatch(title, "Private Browsing|InPrivate|Incognito", RegexOptions.IgnoreCase)) return null; // never look at private windows

        var parts = title.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        // Drop the browser's own name and anything after it (Edge adds the profile: "Page - Personal - Microsoft Edge").
        int brand = parts.FindIndex(p => BrowserWords.Any(b => p.Equals(b, StringComparison.OrdinalIgnoreCase)));
        if (brand > 0) parts.RemoveRange(brand, parts.Count - brand);
        else if (brand == 0) return null; // nothing but the browser: a new tab
        // shortcut: an Edge profile name ("Personal") before the brand would read as a site; upgrade with UI Automation's URL bar if it shows up.

        for (int i = 0; i < parts.Count; i++) parts[i] = Count().Replace(parts[i], "").Trim(); // "(66) Home" → "Home"
        parts.RemoveAll(p => p.Length == 0);
        if (parts.Count == 0) return null;

        for (int i = parts.Count - 1; i >= 0; i--) // the site name is usually last, sometimes first
            if (Match(parts[i]) is { } known) return known;
        if (parts.Any(p => Subreddit().IsMatch(p))) return "Reddit";
        // "Caedrel - Live on Twitch": the site named inside the last part. Last part only, so "Using Claude - Medium" stays Medium.
        foreach (var k in Known)
            if (k.Name.Length >= 4 && Regex.IsMatch(parts[^1], $@"(^|\s){Regex.Escape(k.Name)}(\s|$)", RegexOptions.IgnoreCase)) return k.Name;

        var last = parts[^1];
        if (Domain().IsMatch(last)) return last.ToLowerInvariant();
        if (parts.Count >= 2 && last.Length <= 30 && !last.Contains('@')) return last;
        return null;
    }

    static string? Match(string part)
    {
        foreach (var k in Known)
            if (part.Equals(k.Name, StringComparison.OrdinalIgnoreCase) || k.Aliases.Any(a => part.Equals(a, StringComparison.OrdinalIgnoreCase)))
                return k.Name;
        return null;
    }

    public static string? CategoryOf(string site) =>
        Known.FirstOrDefault(k => k.Name.Equals(site, StringComparison.OrdinalIgnoreCase)).Category;

    [GeneratedRegex(@"^\(\d+\+?\)\s*")] private static partial Regex Count();
    [GeneratedRegex(@"(^|\s)r/\w+")] private static partial Regex Subreddit();
    [GeneratedRegex(@"^[\w-]+(\.[\w-]+)+$")] private static partial Regex Domain();
}
