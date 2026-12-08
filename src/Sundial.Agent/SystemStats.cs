using System.Runtime.InteropServices;

namespace Sundial;

// Machine-wide CPU, memory and GPU. The agent saves a sample every 30 s; the dashboard and popup read it live.
public sealed unsafe partial class SystemStats : IDisposable
{
    long _idle, _kernel, _user;
    nint _gpuQuery, _gpuCounter, _vramQuery, _vramCounter;
    double? _vramTotal;

    public SystemStats()
    {
        GetSystemTimes(out _idle, out _kernel, out _user);
        // GPU "3D" engine use summed over processes: the same number Task Manager shows.
        if (PdhOpenQueryW(0, 0, out _gpuQuery) == 0 &&
            PdhAddEnglishCounterW(_gpuQuery, @"\GPU Engine(*engtype_3D)\Utilization Percentage", 0, out _gpuCounter) == 0)
            PdhCollectQueryData(_gpuQuery);
        else
            _gpuQuery = 0;
    }

    public double Cpu()
    {
        GetSystemTimes(out var idle, out var kernel, out var user);
        double total = (kernel - _kernel) + (user - _user); // kernel time includes idle time
        double busy = total - (idle - _idle);
        (_idle, _kernel, _user) = (idle, kernel, user);
        return total > 0 ? Math.Clamp(busy / total, 0, 1) : 0;
    }

    public (double UsedGb, double TotalGb) Memory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
        GlobalMemoryStatusEx(&m);
        const double Gb = 1024d * 1024 * 1024;
        return ((m.ullTotalPhys - m.ullAvailPhys) / Gb, m.ullTotalPhys / Gb);
    }

    // null when this machine/driver does not expose GPU counters. perProcess: filled with each process id's share, if given.
    public double? Gpu(Dictionary<int, double>? perProcess = null)
    {
        if (_gpuQuery == 0 || PdhCollectQueryData(_gpuQuery) != 0) return null;
        uint size = 0, count;
        if (PdhGetFormattedCounterArrayW(_gpuCounter, PDH_FMT_DOUBLE, ref size, out count, null) != PDH_MORE_DATA) return 0;
        var buf = new byte[size];
        fixed (byte* p = buf)
        {
            if (PdhGetFormattedCounterArrayW(_gpuCounter, PDH_FMT_DOUBLE, ref size, out count, p) != 0) return null;
            double sum = 0;
            var items = (PDH_FMT_COUNTERVALUE_ITEM*)p;
            for (int i = 0; i < count; i++)
            {
                if (items[i].CStatus > 1) continue;
                sum += items[i].Value;
                // Instances read "pid_1234_luid_0x..._phys_0_eng_0_engtype_3D".
                if (perProcess != null && Pid(new string((char*)items[i].Name)) is { } pid)
                    perProcess[pid] = perProcess.GetValueOrDefault(pid) + items[i].Value / 100;
            }
            return Math.Clamp(sum / 100, 0, 1);
        }
    }

    // Graphics memory in use (GB) on the busiest card, and its size when the driver reports it. Opened on first use (the overlay).
    public (double Used, double? Total)? Vram()
    {
        if (_vramQuery == 0)
        {
            if (PdhOpenQueryW(0, 0, out _vramQuery) != 0 || PdhAddEnglishCounterW(_vramQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", 0, out _vramCounter) != 0)
                _vramQuery = -1;
            _vramTotal = VramTotal();
        }
        if (_vramQuery == -1 || PdhCollectQueryData(_vramQuery) != 0) return null;
        uint size = 0, count;
        if (PdhGetFormattedCounterArrayW(_vramCounter, PDH_FMT_DOUBLE, ref size, out count, null) != PDH_MORE_DATA) return null;
        var buf = new byte[size];
        fixed (byte* p = buf)
        {
            if (PdhGetFormattedCounterArrayW(_vramCounter, PDH_FMT_DOUBLE, ref size, out count, p) != 0) return null;
            double max = 0;
            var items = (PDH_FMT_COUNTERVALUE_ITEM*)p;
            for (int i = 0; i < count; i++) if (items[i].CStatus <= 1) max = Math.Max(max, items[i].Value);
            return (max / (1L << 30), _vramTotal);
        }
    }

    // The largest graphics card's memory, from the display drivers' registry keys (bytes in HardwareInformation.qwMemorySize).
    static double? VramTotal()
    {
        long max = 0;
        using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (var name in cls?.GetSubKeyNames() ?? [])
            try
            {
                using var k = cls!.OpenSubKey(name);
                if (k?.GetValue("HardwareInformation.qwMemorySize") is long q) max = Math.Max(max, q);
            }
            catch (System.Security.SecurityException) { } // the "Properties" key is admin-only
        return max > 0 ? max / (double)(1L << 30) : null;
    }

    public static int? Pid(string instance)
    {
        if (!instance.StartsWith("pid_", StringComparison.Ordinal)) return null;
        int end = instance.IndexOf('_', 4);
        return end > 4 && int.TryParse(instance.AsSpan(4, end - 4), out var pid) ? pid : null;
    }

    public void Dispose()
    {
        if (_gpuQuery != 0) PdhCloseQuery(_gpuQuery);
        if (_vramQuery is not (0 or -1)) PdhCloseQuery(_vramQuery);
        _gpuQuery = 0;
    }

    const uint PDH_FMT_DOUBLE = 0x200;
    const uint PDH_MORE_DATA = 0x800007D2;

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }

    [StructLayout(LayoutKind.Sequential)]
    struct PDH_FMT_COUNTERVALUE_ITEM { public nint Name; public uint CStatus; public double Value; }

    [LibraryImport("kernel32.dll")] private static partial int GetSystemTimes(out long idle, out long kernel, out long user);
    [LibraryImport("kernel32.dll")] private static partial int GlobalMemoryStatusEx(MEMORYSTATUSEX* m);
    [LibraryImport("pdh.dll")] private static partial uint PdhOpenQueryW(nint source, nint user, out nint query);
    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [LibraryImport("pdh.dll")] private static partial uint PdhCollectQueryData(nint query);
    [LibraryImport("pdh.dll")] private static partial uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, byte* items);
    [LibraryImport("pdh.dll")] private static partial uint PdhCloseQuery(nint query);
}
