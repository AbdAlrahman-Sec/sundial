using System.Runtime.InteropServices;

namespace Sundial.Agent;

// One performance counter with any number of instances ("\Processor(*)\% Processor Time").
sealed unsafe partial class Pdh : IDisposable
{
    nint _query, _counter;

    public Pdh(string path)
    {
        if (PdhOpenQueryW(0, 0, out _query) != 0 || PdhAddEnglishCounterW(_query, path, 0, out _counter) != 0) { Dispose(); return; }
        PdhCollectQueryData(_query);
    }

    public List<(string Name, double Value)> Values()
    {
        var list = new List<(string, double)>();
        if (_query == 0 || PdhCollectQueryData(_query) != 0) return list;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(_counter, 0x200, ref size, out _, null) != 0x800007D2) return list;
        var buf = new byte[size];
        fixed (byte* p = buf)
        {
            if (PdhGetFormattedCounterArrayW(_counter, 0x200, ref size, out var count, p) != 0) return list;
            var items = (Item*)p;
            for (int i = 0; i < count; i++)
                if (items[i].CStatus <= 1) list.Add((new string((char*)items[i].Name), items[i].Value));
        }
        return list;
    }

    public void Dispose()
    {
        if (_query != 0) PdhCloseQuery(_query);
        _query = 0;
    }

    [StructLayout(LayoutKind.Sequential)] struct Item { public nint Name; public uint CStatus; public double Value; }
    [LibraryImport("pdh.dll")] private static partial uint PdhOpenQueryW(nint source, nint user, out nint query);
    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [LibraryImport("pdh.dll")] private static partial uint PdhCollectQueryData(nint query);
    [LibraryImport("pdh.dll")] private static partial uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, byte* items);
    [LibraryImport("pdh.dll")] private static partial uint PdhCloseQuery(nint query);
}
