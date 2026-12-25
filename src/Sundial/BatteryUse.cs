using System.Runtime.InteropServices;

namespace Sundial.App;

public sealed record BatteryPoint(DateTime At, int Percent, bool Plugged);
public sealed record BatteryApp(string Name, string? Icon, double Percent, TimeSpan Time);
// Design and Full in the same unit; Cycles 0 when the battery doesn't count them.
public sealed record BatteryHealth(double Design, double Full, int Cycles);

// Where the charge went, and how much the battery still holds against new. Read only while the System page is open.
public static unsafe partial class BatteryUse
{
    // Each percent lost on battery goes to the apps in front meanwhile, by time; the rest went while nobody was at the PC.
    // Both lists oldest first. Pure, so it is easy to test.
    public static (double Total, double Away, List<BatteryApp> Apps) Split(List<BatteryPoint> charge, List<(DateTime Start, DateTime End, string Name, string? Icon)> sessions)
    {
        double total = 0, given = 0;
        var apps = new Dictionary<string, BatteryApp>();
        int first = 0;
        for (int i = 1; i < charge.Count; i++)
        {
            var (a, b) = (charge[i - 1], charge[i]);
            if (a.Plugged || b.At <= a.At) continue;
            double drop = Math.Max(0, a.Percent - b.Percent);
            total += drop;
            while (first < sessions.Count && sessions[first].End <= a.At) first++;
            for (int s = first; s < sessions.Count && sessions[s].Start < b.At; s++)
            {
                var (start, end, name, icon) = sessions[s];
                var time = (end < b.At ? end : b.At) - (start > a.At ? start : a.At);
                if (time <= TimeSpan.Zero) continue;
                double share = drop * (time / (b.At - a.At));
                given += share;
                var old = apps.GetValueOrDefault(name) ?? new(name, icon, 0, default);
                apps[name] = old with { Percent = old.Percent + share, Time = old.Time + time };
            }
        }
        return (total, Math.Max(0, total - given), apps.Values.OrderByDescending(x => x.Percent).ToList());
    }

    // What each battery was made to hold and holds now, added up; null when Windows can't say.
    public static BatteryHealth? Health()
    {
        double design = 0, full = 0;
        int cycles = 0;
        var kind = new Guid("72631E54-78A4-11D0-BCF7-00AA00B7B32A"); // GUID_DEVCLASS_BATTERY
        if (CM_Get_Device_Interface_List_SizeW(out int length, kind, 0, 0) != 0 || length <= 1) return null;
        var names = new char[length];
        fixed (char* p = names) if (CM_Get_Device_Interface_ListW(kind, 0, p, length, 0) != 0) return null;
        foreach (var path in new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            using var h = CreateFileW(path, 0xC0000000, 3, 0, 3, 0, 0); // read and write, shared, existing
            if (h.IsInvalid) continue;
            uint wait = 0, tag = 0;
            if (DeviceIoControl(h, 0x294040 /* IOCTL_BATTERY_QUERY_TAG */, &wait, 4, &tag, 4, out _, 0) == 0 || tag == 0) continue; // an empty bay
            var ask = new Query { Tag = tag };
            Info info;
            if (DeviceIoControl(h, 0x294044 /* IOCTL_BATTERY_QUERY_INFORMATION */, &ask, sizeof(Query), &info, sizeof(Info), out _, 0) == 0) continue;
            if ((info.Capabilities & 0x80000000) == 0 || info.Designed is 0 or uint.MaxValue || info.Full is 0 or uint.MaxValue) continue; // not a system battery, or unknown
            design += info.Designed;
            full += info.Full;
            cycles = Math.Max(cycles, (int)Math.Min(info.Cycles, 100_000));
        }
        return design > 0 ? new(design, full, cycles) : null;
    }

    public static string HealthText(BatteryHealth? h) => h == null ? "–" : $"{Math.Min(100, h.Full / h.Design * 100):0}% of new{(h.Cycles > 0 ? $" · {h.Cycles} charges" : "")}";

    [StructLayout(LayoutKind.Sequential)] struct Query { public uint Tag; public int Level; public int AtRate; } // Level 0: BatteryInformation
    [StructLayout(LayoutKind.Sequential)] struct Info { public uint Capabilities, Technology, Chemistry, Designed, Full, Alert1, Alert2, Bias, Cycles; } // Technology: a byte and 3 reserved

    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Get_Device_Interface_List_SizeW(out int length, in Guid kind, nint device, uint flags);
    [LibraryImport("cfgmgr32.dll")] private static partial int CM_Get_Device_Interface_ListW(in Guid kind, nint device, char* buffer, int length, uint flags);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [LibraryImport("kernel32.dll")] private static partial int DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, void* input, int inputSize, void* output, int outputSize, out int returned, nint overlapped);
}
