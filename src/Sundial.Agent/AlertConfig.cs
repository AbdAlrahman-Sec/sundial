using System.Globalization;

namespace Sundial;

// Every alert's adjustable numbers, how it is shown and how often it may repeat. Shared by the agent and the dashboard (linked into both),
// so the numbers the Alerts settings page shows are the ones the agent uses. Stored in the settings table:
//   sensitivity      low | normal | high pick a preset for every number; custom = the user's own numbers below
//   t.<knob>         one number set by hand (used when sensitivity is custom)
//   style.<kind>     banner (pops up, stays in the notification center) | silent (notification center only) | app (only Sundial's history)
//   repeat.<kind>    0 = as often as the alert itself allows, otherwise at most once every N minutes for the same thing
//   alert.sound      0 = notifications make no sound
public sealed record Knob(string Key, string Label, string Unit, double Low, double Normal, double High, double Min, double Max);

public static class AlertConfig
{
    //                                                                                                 Less    Normal  More    min   max
    public static readonly Dictionary<string, Knob[]> Knobs = new()
    {
        ["limit"] = [new("limit.warn", "Warn", "min before", 5, 5, 5, 1, 60)],
        ["day"] = [new("day.percent", "Above your 7-day average by", "%", 100, 50, 25, 5, 500),
                   new("day.minutes", "and at least", "min", 120, 60, 30, 5, 600)],
        ["cpu"] = [new("cpu.percent", "CPU above", "%", 35, 20, 10, 1, 100),
                   new("cpu.minutes", "for", "min", 20, 10, 5, 1, 240)],
        ["diskio"] = [new("diskio.mbps", "Above", "MB/s", 50, 30, 15, 1, 5000),
                      new("diskio.minutes", "for", "min", 15, 10, 5, 1, 240)],
        ["memory"] = [new("memory.times", "An app above", "× its usual", 4, 3, 2, 1.5, 20),
                      new("memory.mb", "and over", "MB", 2048, 1024, 512, 64, 65536),
                      new("memory.full", "Or all memory above", "% in use", 95, 90, 85, 50, 99)],
        ["leak"] = [new("leak.mb", "Grows by", "MB in 2 hours", 1024, 512, 256, 64, 65536)],
        ["temp"] = [new("temp.cpu", "CPU", "°C", 90, 90, 90, 50, 110),
                    new("temp.gpu", "GPU", "°C", 85, 85, 85, 50, 110),
                    new("temp.drive", "Drive", "°C", 70, 70, 70, 40, 90)],
        ["disk"] = [new("disk.percent", "Free space under", "%", 10, 10, 10, 1, 50),
                    new("disk.gb", "and under", "GB", 20, 20, 20, 1, 1000)],
        ["restart"] = [new("restart.days", "No restart for", "days", 21, 14, 7, 1, 90)],
    };

    public static readonly (int Minutes, string Label)[] Repeats = [(0, "Every time"), (60, "Hourly at most"), (1440, "Daily at most")];
    public static readonly (string Style, string Label)[] Styles = [("banner", "Banner"), ("silent", "Silent"), ("app", "Sundial only")];

    public static Knob Find(string key) => Knobs.Values.SelectMany(k => k).First(k => k.Key == key);

    public static double Preset(Knob k, string? level) => level switch { "low" => k.Low, "high" => k.High, _ => k.Normal };

    public static double Value(IReadOnlyDictionary<string, string> s, string key)
    {
        var k = Find(key);
        var level = s.GetValueOrDefault("sensitivity");
        if (level == "custom" && s.TryGetValue("t." + key, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return Math.Clamp(d, k.Min, k.Max);
        return Preset(k, level);
    }

    public static string Style(IReadOnlyDictionary<string, string> s, string kind) =>
        s.GetValueOrDefault("style." + kind) is { } style && style is "silent" or "app" ? style : "banner";

    public static int Repeat(IReadOnlyDictionary<string, string> s, string kind) =>
        int.TryParse(s.GetValueOrDefault("repeat." + kind), out var m) && m > 0 ? m : 0;
}
