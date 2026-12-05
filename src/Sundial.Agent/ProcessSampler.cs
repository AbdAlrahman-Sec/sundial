using System.Runtime.InteropServices;

namespace Sundial.Agent;

// One kernel call lists every process with its CPU time and private memory, so sampling stays cheap:
// no per-process handles, unlike System.Diagnostics.Process.
public sealed unsafe partial class ProcessSampler
{
    const int SystemProcessInformation = 5;
    const uint STATUS_INFO_LENGTH_MISMATCH = 0xC0000004;

    byte[] _buf = new byte[512 * 1024];
    readonly Dictionary<(nint Pid, long Created), long> _prevCpu = new();
    DateTime _prevTime;

    // Process id -> program name, from the last Sample: to put other per-process numbers (GPU) under the same names.
    public Dictionary<int, string> Names { get; } = new();

    // Per program name: share of the whole machine's CPU since the last call, and private working set in bytes.
    public List<(string Name, double Cpu, long Mem)> Sample(DateTime now)
    {
        var result = new Dictionary<string, (double Cpu, long Mem)>(StringComparer.OrdinalIgnoreCase);
        if (IntPtr.Size != 8) return []; // the offsets below are for 64-bit Windows

        int needed;
        uint status;
        while ((status = Query(out needed)) == STATUS_INFO_LENGTH_MISMATCH)
            _buf = new byte[Math.Max(needed, _buf.Length) + 64 * 1024];
        if (status != 0) return [];

        double elapsed = (now - _prevTime).Ticks * (double)Environment.ProcessorCount; // CPU times are in 100 ns ticks
        bool first = _prevTime == default;
        var seen = new Dictionary<(nint, long), long>(_prevCpu.Count);
        Names.Clear();

        fixed (byte* start = _buf)
        {
            byte* p = start;
            while (true)
            {
                nint pid = *(nint*)(p + 0x50);
                if (pid != 0) // 0 = System Idle Process
                {
                    long created = *(long*)(p + 0x20);
                    long cpu = *(long*)(p + 0x28) + *(long*)(p + 0x30); // user + kernel
                    long mem = *(long*)(p + 0x08);                       // private working set (Task Manager's "Memory")
                    ushort nameLen = *(ushort*)(p + 0x38);
                    char* namePtr = *(char**)(p + 0x40);
                    string name = namePtr == null ? "System" : new string(namePtr, 0, nameLen / 2);

                    Names[(int)pid] = name;
                    var key = (pid, created);
                    seen[key] = cpu;
                    double share = !first && _prevCpu.TryGetValue(key, out var before) && elapsed > 0
                        ? Math.Max(0, cpu - before) / elapsed : 0;

                    var agg = result.GetValueOrDefault(name);
                    result[name] = (agg.Cpu + share, agg.Mem + mem);
                }
                uint next = *(uint*)p;
                if (next == 0) break;
                p += next;
            }
        }

        _prevCpu.Clear();
        foreach (var kv in seen) _prevCpu[kv.Key] = kv.Value;
        _prevTime = now;
        return result.Select(kv => (kv.Key, kv.Value.Cpu, kv.Value.Mem)).ToList();
    }

    uint Query(out int needed)
    {
        fixed (byte* b = _buf)
        {
            int n;
            var s = NtQuerySystemInformation(SystemProcessInformation, b, _buf.Length, &n);
            needed = n;
            return s;
        }
    }

    [LibraryImport("ntdll.dll")]
    private static partial uint NtQuerySystemInformation(int infoClass, byte* buffer, int length, int* returned);
}
