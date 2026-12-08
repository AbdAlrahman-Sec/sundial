using System.Runtime.InteropServices;
using static Sundial.Agent.Native;

namespace Sundial.Agent;

// Temperatures Windows hands out without a kernel driver: each GPU (the number Task Manager shows) and each drive
// that reports one (NVMe, most SATA SSDs). CPU temperature needs a driver reading the processor's registers, which
// Sundial won't install: it's read from LibreHardwareMonitor instead, when that is running. Versions up to 0.9.x
// published to WMI; newer ones only through their web server (Options → Remote Web Server, best on 127.0.0.1).
public sealed unsafe partial class Temps : IDisposable
{
    readonly List<(uint Handle, string Name)> _gpus = [];
    readonly List<(int Index, string Name)> _drives = [];
    volatile List<(string, string, double)> _cpus = [];

    public Temps(bool watchCpu = true, int cpuEveryMs = 15_000)
    {
        try { OpenGpus(); } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        for (int i = 0; i < 16; i++)
            if (DriveName(i) is { } name) _drives.Add((i, name));
        // WMI calls can take a moment and want an MTA thread: ask from our own thread, keep the last answer.
        if (watchCpu)
            new Thread(() =>
            {
                CoInitializeEx(0, 0); // COINIT_MULTITHREADED
                while (true)
                {
                    try { _cpus = CpuFromLibreHardwareMonitor() is { Count: > 0 } wmi ? wmi : CpuFromWebServer(); } catch (Exception) { _cpus = []; }
                    Thread.Sleep(cpuEveryMs);
                }
            }) { IsBackground = true, Name = "cpu temperature" }.Start();
    }

    // CPU package temperature per processor, from LibreHardwareMonitor's WMI sensors. Empty when it isn't running.
    public static List<(string Kind, string Sensor, double Celsius)> CpuFromLibreHardwareMonitor()
    {
        const string Ns = @"root\LibreHardwareMonitor";
        var sensors = Wmi.Query(Ns, "SELECT Name, Value, Parent FROM Sensor WHERE SensorType = 'Temperature'", "Name", "Value", "Parent");
        if (sensors == null || sensors.Count == 0) return [];
        var cpus = Wmi.Query(Ns, "SELECT Identifier, Name FROM Hardware WHERE HardwareType = 'Cpu'", "Identifier", "Name") ?? [];
        var list = new List<(string, string, double)>();
        foreach (var cpu in cpus)
        {
            if (cpu["Identifier"] is not string id) continue;
            var temps = sensors.Where(s => s["Parent"] as string == id && s["Value"] is double v && v is > 0 and < 150)
                .Select(s => (Name: s["Name"] as string ?? "", C: (double)s["Value"]!)).ToList();
            if (temps.Count == 0) continue;
            list.Add(("cpu", cpu["Name"] as string ?? "CPU", PickCpu(temps)));
        }
        return list;
    }

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    // LibreHardwareMonitor's web server (port 8085): a tree of nodes, each with Text, Value ("45.0 °C") and Children.
    // A CPU is a node whose icon is cpu.png; its "Temperatures" child holds the sensors.
    public static List<(string Kind, string Sensor, double Celsius)> CpuFromWebServer(string url = "http://127.0.0.1:8085/data.json")
    {
        string json;
        try { json = Http.GetStringAsync(url).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return []; } // not running, or the server is off
        return CpuFromJson(json);
    }

    public static List<(string Kind, string Sensor, double Celsius)> CpuFromJson(string json)
    {
        var list = new List<(string, string, double)>();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        void Walk(System.Text.Json.JsonElement node)
        {
            if (Str(node, "ImageURL")?.EndsWith("cpu.png", StringComparison.OrdinalIgnoreCase) == true)
            {
                var temps = Children(node).Where(c => Str(c, "Text") == "Temperatures").SelectMany(Children)
                    .Select(s => (Name: Str(s, "Text") ?? "", C: Celsius(Str(s, "Value")))).Where(t => t.C is > 0 and < 150).Select(t => (t.Name, t.C!.Value)).ToList();
                if (temps.Count > 0) list.Add(("cpu", Str(node, "Text") ?? "CPU", PickCpu(temps)));
                return;
            }
            foreach (var c in Children(node)) Walk(c);
        }
        Walk(doc.RootElement);
        return list;
    }

    static IEnumerable<System.Text.Json.JsonElement> Children(System.Text.Json.JsonElement n) =>
        n.ValueKind == System.Text.Json.JsonValueKind.Object && n.TryGetProperty("Children", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Array
            ? c.EnumerateArray() : [];

    static string? Str(System.Text.Json.JsonElement n, string name) =>
        n.ValueKind == System.Text.Json.JsonValueKind.Object && n.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;

    // "45.0 °C" or "45,0 °C" (the server formats with its own locale).
    static double? Celsius(string? value)
    {
        if (value == null || !value.Contains("°C")) return null;
        var num = value[..value.IndexOf("°C")].Trim().Replace(',', '.');
        return double.TryParse(num, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var c) ? c : null;
    }

    // The one number to show for a CPU: the package sensor (Intel), Tctl/Tdie (AMD), else the hottest core.
    public static double PickCpu(IReadOnlyList<(string Name, double C)> temps) =>
        temps.FirstOrDefault(t => t.Name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase)).C is > 0 and var p ? p
        : temps.FirstOrDefault(t => t.Name.StartsWith("Core (Tctl", StringComparison.OrdinalIgnoreCase)).C is > 0 and var a ? a
        : temps.Max(t => t.C);

    // Just the hottest CPU and GPU, for the overlay: no drive queries, CPU from the last background read.
    public (double? Cpu, double? Gpu) CpuGpu()
    {
        double? cpu = _cpus.Count > 0 ? _cpus.Max(c => c.Item3) : null, gpu = null;
        foreach (var (h, _) in _gpus)
            if (GpuTemp(h) is { } c && c > (gpu ?? double.MinValue)) gpu = c;
        return (cpu, gpu);
    }

    // Every sensor that answered: kind ("cpu", "gpu" or "drive"), name, °C.
    public List<(string Kind, string Sensor, double Celsius)> Read()
    {
        var list = new List<(string, string, double)>(_cpus);
        foreach (var (h, name) in _gpus)
            if (GpuTemp(h) is { } c) list.Add(("gpu", name, c));
        foreach (var (i, name) in _drives)
            if (DriveTemp(i) is { } c) list.Add(("drive", name, c));
        return list;
    }

    // ---- GPU: D3DKMT adapter performance data (Windows 10 2004+, WDDM 2.4+) ----

    const int KMTQAITYPE_ADAPTERREGISTRYINFO = 8, KMTQAITYPE_ADAPTERPERFDATA = 62;

    [StructLayout(LayoutKind.Sequential)] struct ADAPTERINFO { public uint hAdapter; public long Luid; public uint NumOfSources; public int Precise; }
    [StructLayout(LayoutKind.Sequential)] struct ENUMADAPTERS2 { public uint NumAdapters; public ADAPTERINFO* pAdapters; }
    [StructLayout(LayoutKind.Sequential)] struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public void* pData; public uint DataSize; }
    [StructLayout(LayoutKind.Sequential)]
    struct PERFDATA
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PCIEBandwidth;
        public uint FanRPM, Power, Temperature; // Temperature in tenths of a degree
        public byte PowerStateOverride;
    }

    void OpenGpus()
    {
        var e = new ENUMADAPTERS2();
        if (D3DKMTEnumAdapters2(&e) != 0 || e.NumAdapters == 0) return;
        var infos = new ADAPTERINFO[e.NumAdapters];
        fixed (ADAPTERINFO* p = infos)
        {
            e.pAdapters = p;
            if (D3DKMTEnumAdapters2(&e) != 0) return;
        }
        var seen = new HashSet<string>();
        foreach (var a in infos.Take((int)e.NumAdapters))
        {
            // Only adapters that report a temperature (not Microsoft Basic Render, not a GPU without the counter).
            if (GpuTemp(a.hAdapter) is null) { Close(a.hAdapter); continue; }
            var name = AdapterName(a.hAdapter) ?? "GPU";
            if (!seen.Add(name)) name += $" ({seen.Count})";
            _gpus.Add((a.hAdapter, name));
        }
    }

    static double? GpuTemp(uint adapter)
    {
        var d = new PERFDATA();
        var q = new QUERYADAPTERINFO { hAdapter = adapter, Type = KMTQAITYPE_ADAPTERPERFDATA, pData = &d, DataSize = (uint)sizeof(PERFDATA) };
        return D3DKMTQueryAdapterInfo(&q) == 0 && d.Temperature > 0 ? d.Temperature / 10.0 : null;
    }

    static string? AdapterName(uint adapter)
    {
        var buf = new char[260 * 4]; // AdapterString, BiosString, DacType, ChipType
        fixed (char* p = buf)
        {
            var q = new QUERYADAPTERINFO { hAdapter = adapter, Type = KMTQAITYPE_ADAPTERREGISTRYINFO, pData = p, DataSize = (uint)(buf.Length * 2) };
            if (D3DKMTQueryAdapterInfo(&q) != 0) return null;
            var s = new string(p).Trim();
            return s.Length > 0 ? s : null;
        }
    }

    static void Close(uint adapter) { uint h = adapter; D3DKMTCloseAdapter(&h); }

    // ---- Drives: IOCTL_STORAGE_QUERY_PROPERTY, opened with no access rights (no admin needed) ----

    const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    const int StorageDeviceProperty = 0, StorageDeviceTemperatureProperty = 52;

    static string? DriveName(int index)
    {
        var buf = Query(index, StorageDeviceProperty, 1024);
        if (buf == null || buf.Length < 28) return null;
        int product = BitConverter.ToInt32(buf, 16); // STORAGE_DEVICE_DESCRIPTOR.ProductIdOffset
        if (product <= 0 || product >= buf.Length) return null;
        int end = Array.IndexOf(buf, (byte)0, product);
        var name = System.Text.Encoding.ASCII.GetString(buf, product, (end < 0 ? buf.Length : end) - product).Trim();
        return DriveTemp(index) == null ? null : name.Length > 0 ? name : $"Drive {index}";
    }

    static double? DriveTemp(int index)
    {
        // STORAGE_TEMPERATURE_DATA_DESCRIPTOR: 24-byte header (InfoCount at 12), then 16-byte entries (Temperature at +2).
        var buf = Query(index, StorageDeviceTemperatureProperty, 24 + 16 * 4);
        if (buf == null || buf.Length < 40 || BitConverter.ToUInt16(buf, 12) == 0) return null;
        short c = BitConverter.ToInt16(buf, 24 + 2);
        return c is > 0 and < 150 ? c : null;
    }

    static byte[]? Query(int index, int property, int size)
    {
        var h = CreateFileW($@"\\.\PhysicalDrive{index}", 0, 3, 0, 3, 0, 0); // no access, share read/write, open existing
        if (h == -1) return null;
        try
        {
            var buf = new byte[size];
            int* query = stackalloc int[3] { property, 0, 0 }; // STORAGE_PROPERTY_QUERY: PropertyId, PropertyStandardQuery
            fixed (byte* p = buf)
                return DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, query, 12, p, (uint)size, out var got, 0) != 0 && got > 0 ? buf[..(int)got] : null;
        }
        finally { CloseHandle(h); }
    }

    public void Dispose()
    {
        foreach (var (h, _) in _gpus) Close(h);
        _gpus.Clear();
    }

    [LibraryImport("gdi32.dll")] private static partial int D3DKMTEnumAdapters2(ENUMADAPTERS2* e);
    [LibraryImport("gdi32.dll")] private static partial int D3DKMTQueryAdapterInfo(QUERYADAPTERINFO* q);
    [LibraryImport("gdi32.dll")] private static partial int D3DKMTCloseAdapter(uint* h);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll")] private static partial int DeviceIoControl(nint h, uint code, void* inBuf, uint inSize, void* outBuf, uint outSize, out uint returned, nint overlapped);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(nint h);
}
