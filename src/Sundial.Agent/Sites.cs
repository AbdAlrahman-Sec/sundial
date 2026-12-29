using System.Text.RegularExpressions;

namespace Sundial;

// Shared by the agent and the dashboard (linked into both projects).
// Sites come from the browser's address bar (title as fallback); only the site name is ever kept, never the page or its title.
public static partial class Sites
{
    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "zen.exe", "firefox.exe", "chrome.exe", "msedge.exe", "brave.exe", "opera.exe", "opera_gx.exe", "vivaldi.exe",
        "arc.exe", "librewolf.exe", "floorp.exe", "waterfox.exe", "chromium.exe", "thorium.exe",
    };

    public static bool IsBrowser(string? exePath) => exePath != null && Browsers.Contains(Path.GetFileName(exePath));

    // Site name → category, title spellings, and addresses ("host" or "host/path start"; subdomains match too).
    // The longest matching address wins, so docs.google.com/spreadsheets beats google.com.
    static readonly (string Name, string Category, string[] Aliases, string[] Domains)[] Known =
    [
        ("YouTube", "Entertainment", [], ["youtube.com", "youtu.be"]), ("Netflix", "Entertainment", [], ["netflix.com"]),
        ("Twitch", "Entertainment", [], ["twitch.tv"]), ("Spotify", "Entertainment", ["Spotify Web Player"], ["spotify.com"]),
        ("Prime Video", "Entertainment", [], ["primevideo.com"]), ("Disney+", "Entertainment", [], ["disneyplus.com"]),
        ("GitHub", "Productivity", [], ["github.com"]), ("GitLab", "Productivity", [], ["gitlab.com"]),
        ("Stack Overflow", "Productivity", [], ["stackoverflow.com"]),
        ("ChatGPT", "Productivity", [], ["chatgpt.com", "chat.openai.com"]), ("Claude", "Productivity", [], ["claude.ai"]),
        ("Gemini", "Productivity", [], ["gemini.google.com"]),
        ("Google Docs", "Productivity", [], ["docs.google.com/document"]), ("Google Sheets", "Productivity", [], ["docs.google.com/spreadsheets"]),
        ("Google Slides", "Productivity", [], ["docs.google.com/presentation"]), ("Google Drive", "Productivity", [], ["drive.google.com"]),
        ("Notion", "Productivity", [], ["notion.so", "notion.site"]), ("Figma", "Productivity", [], ["figma.com"]),
        ("Jira", "Productivity", [], ["atlassian.net"]), ("Confluence", "Productivity", [], ["atlassian.net/wiki"]),
        ("Trello", "Productivity", [], ["trello.com"]), ("Google Calendar", "Productivity", [], ["calendar.google.com"]),
        ("Wikipedia", "Productivity", [], ["wikipedia.org"]),
        ("Gmail", "Communication", [], ["mail.google.com"]),
        ("Outlook", "Communication", [], ["outlook.live.com", "outlook.office.com", "outlook.office365.com"]),
        ("WhatsApp", "Communication", [], ["web.whatsapp.com"]), ("Telegram", "Communication", ["Telegram Web"], ["web.telegram.org"]),
        ("Discord", "Communication", [], ["discord.com"]), ("Slack", "Communication", [], ["slack.com"]),
        ("Microsoft Teams", "Communication", [], ["teams.microsoft.com", "teams.live.com"]), ("Messenger", "Communication", [], ["messenger.com"]),
        ("Reddit", "Social", ["Reddit - Dive into anything"], ["reddit.com"]), ("X", "Social", ["Twitter"], ["x.com", "twitter.com"]),
        ("Facebook", "Social", [], ["facebook.com"]), ("Instagram", "Social", ["Instagram photos and videos"], ["instagram.com"]),
        ("LinkedIn", "Social", [], ["linkedin.com"]), ("TikTok", "Social", [], ["tiktok.com"]), ("Pinterest", "Social", [], ["pinterest.com"]),
        ("Threads", "Social", [], ["threads.net", "threads.com"]), ("Bluesky", "Social", [], ["bsky.app"]),
        ("Google Search", "Utilities", [], ["google.com"]), ("Google Maps", "Utilities", [], ["google.com/maps", "maps.google.com"]),
        ("Google Translate", "Utilities", [], ["translate.google.com"]),
        ("Amazon", "Shopping", [], ["amazon.com"]), ("eBay", "Shopping", [], ["ebay.com"]), ("AliExpress", "Shopping", [], ["aliexpress.com"]),
    ];

    static readonly HashSet<string> Gecko = new(StringComparer.OrdinalIgnoreCase) { "zen.exe", "firefox.exe", "librewolf.exe", "floorp.exe", "waterfox.exe" };

    // Firefox-family browsers name their address bar differently from Chromium ones.
    public static bool IsGecko(string? exePath) => exePath != null && Gecko.Contains(Path.GetFileName(exePath));

    // Firefox and its relatives end every normal title with their own name after a dash; a private window has more words around the name,
    // in the browser's language. Edge writes InPrivate in every language.
    public static bool IsPrivate(string? title, bool gecko = false) => title != null
        && (PrivateWords().IsMatch(title) || gecko && GeckoName().IsMatch(title) && !GeckoNormal().IsMatch(title));

    // Chrome and its relatives tell only screen readers: their name with a word in brackets right after it, "Google Chrome (Incognito)".
    // A profile's name comes after a dash instead: "Google Chrome - Sam (Work)".
    public static bool IsPrivateName(string? name) => name != null && ChromeBrackets().IsMatch(name);

    [GeneratedRegex("Private Browsing|InPrivate|Incognito", RegexOptions.IgnoreCase)] private static partial Regex PrivateWords();
    [GeneratedRegex("Mozilla Firefox|Firefox Developer Edition|Firefox Nightly|Zen Browser|LibreWolf|Floorp|Waterfox")] private static partial Regex GeckoName();
    [GeneratedRegex(@"(^|\s[—–-]\s)(Mozilla Firefox|Firefox Developer Edition|Firefox Nightly|Zen Browser|LibreWolf|Floorp|Waterfox)\s*$")] private static partial Regex GeckoNormal();
    [GeneratedRegex(@"(Google Chrome|Chromium|Brave|Thorium)( Beta| Dev| Canary)?\W{0,2}[(（][^()（）]+[)）]\W?$")] private static partial Regex ChromeBrackets();

    // What the address bar shows → the site. Only the host (and, for a few, the start of the path) is looked at; nothing is kept but the name.
    // "hackerone.com/opportunities/all" → "HackerOne" (spelled as in the title), "zajel.najah.edu/x" → "najah.edu", "about:blank" → null.
    public static string? FromAddress(string? address, string? title = null)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Trim().Contains(' ')) return null; // empty, or search text
        var m = Address().Match(address.Trim());
        if (!m.Success) return null;
        var scheme = m.Groups["scheme"].Value.ToLowerInvariant();
        if (scheme.Length > 0 && scheme is not ("http" or "https")) return null; // chrome://, about:, file:, extensions
        var host = m.Groups["host"].Value.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        if (!host.Contains('.')) return null; // localhost, about:blank
        var path = m.Groups["path"].Value.ToLowerInvariant();

        string? best = null;
        int bestLen = 0;
        foreach (var k in Known)
            foreach (var d in k.Domains)
            {
                int slash = d.IndexOf('/');
                string dh = slash < 0 ? d : d[..slash], dp = slash < 0 ? "" : d[slash..];
                if ((host == dh || host.EndsWith("." + dh)) && path.StartsWith(dp) && d.Length > bestLen) (best, bestLen) = (k.Name, d.Length);
            }
        if (best != null) return best;

        if (IPv4().IsMatch(host)) return host;
        // shortcut: two-letter country domains are guessed (bbc.co.uk, najah.edu.ps) instead of using the public suffix list; upgrade if odd names show up.
        var labels = host.Split('.');
        bool country = labels.Length >= 3 && labels[^1].Length == 2 && (labels[^2].Length <= 3 || labels[^2] is "gov" or "ac");
        var site = string.Join('.', labels[^(country ? 3 : 2)..]);
        // The title's spelling when it is the same name: "hackerone.com" with "... | HackerOne" reads "HackerOne".
        if (FromTitle(title) is { } t && Letters(t) == Letters(site[..site.IndexOf('.')])) return t;
        return site;
    }

    static string Letters(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    static readonly string[] Separators = [" - ", " | ", " · ", " — ", " – ", " / ", " • ", " : "];
    static readonly string[] BrowserWords = ["Zen Browser", "Mozilla Firefox", "Google Chrome", "Microsoft Edge", "Brave", "Opera",
        "Vivaldi", "Arc", "LibreWolf", "Floorp", "Waterfox", "Chromium", "Thorium"];

    // "(66) waliiidr - Twitch — Zen Browser" → "Twitch". null when there is no site to name (new tab, private window, plain page title).
    public static string? FromTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        title = title.Replace("​", "").Trim(); // Edge puts a zero-width space in "Microsoft​ Edge"
        if (IsPrivate(title)) return null; // never look at private windows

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
    [GeneratedRegex(@"^(?:(?<scheme>[a-z][a-z0-9+.-]*)://)?(?<host>[^/?#:\s]+)(?::\d+)?(?<path>/[^?#\s]*)?", RegexOptions.IgnoreCase)] private static partial Regex Address();
    [GeneratedRegex(@"^\d+(\.\d+){3}$")] private static partial Regex IPv4();
}
