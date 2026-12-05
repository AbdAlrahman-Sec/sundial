using System.Runtime.InteropServices;

namespace Sundial;

// Machine-wide CPU, memory and GPU. The agent saves a sample every 30 s; the dashboard and popup read it live.
public sealed unsafe partial class SystemStats : IDisposable
{
    long _idle, _kernel, _user;
    nint _gpuQuery, _gpuCounter;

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

    // null when this machine/driver does not expose GPU counters.
    public double? Gpu()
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
                if (items[i].CStatus <= 1) sum += items[i].Value;
            return Math.Clamp(sum / 100, 0, 1);
        }
    }

    public void Dispose()
    {
        if (_gpuQuery != 0) PdhCloseQuery(_gpuQuery);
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
