using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Sundial.App;

// The dashboard's view of CategoryRules: colors, and the user's own categories (read with every page load).
public static class Categories
{
    public const string Hidden = CategoryRules.Hidden;

    static readonly (string Name, IBrush Color)[] Builtin = CategoryRules.Builtin.Select(c => (c.Name, Brush(c.Color))).ToArray();
    static List<(string Name, IBrush Color)> _all = [.. Builtin];
    static HashSet<string> _custom = new(StringComparer.OrdinalIgnoreCase);
    static HashSet<string> _recolored = new(StringComparer.OrdinalIgnoreCase);

    // Built-in first ("Other" last), then the user's own.
    public static IReadOnlyList<(string Name, IBrush Color)> All => _all;

    public static bool IsCustom(string name) => _custom.Contains(name);

    // A built-in category given another color on the Categories page.
    public static bool IsRecolored(string name) => _recolored.Contains(name);

    // From Data, whenever it reads the database: the user's own categories, and colors chosen for built-in ones.
    public static void SetCustom(IEnumerable<(string Name, string Color)> custom, IReadOnlyDictionary<string, string>? colors = null)
    {
        var list = custom.ToList();
        colors ??= new Dictionary<string, string>();
        _custom = new(list.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        _recolored = new(Builtin.Where(b => colors.ContainsKey(b.Name)).Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
        var builtin = Builtin.Select(b => (b.Name, colors.TryGetValue(b.Name, out var hex) ? Brush(hex) : b.Color)).ToList();
        _all = [.. builtin.Take(builtin.Count - 1), .. list.Select(c => (c.Name, Brush(c.Color))), builtin[^1]];
    }

    public static string Hex(IBrush brush) => ((ISolidColorBrush)brush).Color is var c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : "#808080";

    public static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.TryParse(hex, out var c) ? c : Colors.Gray);

    public static IBrush ColorOf(string category) =>
        _all.FirstOrDefault(c => c.Name.Equals(category, StringComparison.OrdinalIgnoreCase)).Color ?? _all[^1].Color;

    public static string ForApp(string path, string name, IReadOnlyDictionary<string, string> overrides) => Known(CategoryRules.ForApp(path, name, overrides));
    public static string ForSite(string site, IReadOnlyDictionary<string, string> overrides) => Known(CategoryRules.ForSite(site, overrides));
    public static string AppKey(string path) => CategoryRules.AppKey(path);
    public static string SiteKey(string site) => CategoryRules.SiteKey(site);

    // A choice pointing at a category that no longer exists reads "Other".
    static string Known(string category) =>
        category == Hidden || _all.Any(c => c.Name.Equals(category, StringComparison.OrdinalIgnoreCase)) ? category : "Other";

    public static Dictionary<string, double> Minutes(IEnumerable<AppUsage> apps, IEnumerable<SiteUsage> sites) =>
        CategoryRules.Split(apps.Select(a => (a.Category, a.Time.TotalMinutes, a.IsBrowser)), sites.Select(s => (s.Category, s.Time.TotalMinutes)));

    // Time per category, busiest first, a minute or more.
    public static List<(string Name, TimeSpan Time)> Split(IEnumerable<AppUsage> apps, IEnumerable<SiteUsage> sites) =>
        Minutes(apps, sites).Where(kv => kv.Value >= 1).OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, TimeSpan.FromMinutes(kv.Value))).ToList();
}
