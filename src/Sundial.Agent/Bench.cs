using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Sundial;

namespace Sundial.Agent;

// One second of a test: the machine, the tested program, temperatures and frames. Shares are 0..1, memory in GB.
public readonly record struct BenchSample(double T, double Cpu, double CpuCore, double? CpuPerf, double AppCpu, double? Gpu, double? AppGpu,
    double MemUsed, double MemTotal, double AppMem, double? CpuTemp, double? GpuTemp, int? Frames);

// The Test tab: "Sundial.Agent.exe --bench <pid> <seconds> <file> [name]" watches one program every second while it's used,
// then explains what limited it. The dashboard starts it elevated so frames can be counted, and reads the file as it's rewritten.
// A file next to it named <file>.stop ends the test early.
public static partial class Bench
{
    // name: as the Test tab showed it; the process name if not given.
    public static int Run(int pid, int seconds, string outPath, string? name = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        Process target;
        try { target = Process.GetProcessById(pid); }
        catch (ArgumentException) { Write(outPath, "", "", 0, true, "The app was closed before the test started.", null, null, [], "", []); return 1; }
        name ??= target.ProcessName;
        string path = "";
        try { path = target.MainModule?.FileName ?? ""; } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        CoInitializeEx(0, 0); // CPU temperature comes from WMI

        using var sys = new SystemStats();
        using var temps = new Temps(cpuEveryMs: 5000);
        using var cores = new Pdh(@"\Processor(*)\% Processor Time");
        using var perf = new Pdh(@"\Processor Information(_Total)\% Processor Performance");
        var frames = FrameCounter.Start(pid, out var fpsError);
        var samples = new List<BenchSample>();
        var allFrames = new List<long>();
        var clock = Stopwatch.StartNew();
        var cpuBefore = target.TotalProcessorTime;
        sys.Cpu();
        sys.Gpu();
        string stop = outPath + ".stop";

        for (int i = 1; i <= seconds; i++)
        {
            var wait = TimeSpan.FromSeconds(i) - clock.Elapsed;
            if (wait > TimeSpan.Zero) Thread.Sleep(wait);
            if (File.Exists(stop)) break;
            try { target.Refresh(); if (target.HasExited) break; }
            catch (InvalidOperationException) { break; }

            var cpuNow = target.TotalProcessorTime;
            double appCpu = (cpuNow - cpuBefore).TotalSeconds / Environment.ProcessorCount; // over one second
            cpuBefore = cpuNow;
            var byPid = new Dictionary<int, double>();
            var gpu = sys.Gpu(byPid);
            var (used, total) = sys.Memory();
            var core = cores.Values().Where(v => v.Name != "_Total").Select(v => v.Value / 100).DefaultIfEmpty(0).Max();
            double? cpuPerf = perf.Values() is [var p, ..] ? p.Value / 100 : null;
            var t = temps.Read();
            double? cpuT = t.Where(x => x.Kind == "cpu").Select(x => (double?)x.Celsius).Max();
            double? gpuT = t.Where(x => x.Kind == "gpu").Select(x => (double?)x.Celsius).Max();
            int? count = null;
            if (frames != null) { allFrames.AddRange(frames.Take()); count = BenchRule.LastSecond(allFrames, DateTime.UtcNow.ToFileTimeUtc()); }

            samples.Add(new BenchSample(i, sys.Cpu(), Math.Clamp(core, 0, 1), cpuPerf, Math.Clamp(appCpu, 0, 1), gpu,
                gpu == null ? null : Math.Clamp(byPid.GetValueOrDefault(pid), 0, 1), used, total, target.WorkingSet64 / (1024d * 1024 * 1024), cpuT, gpuT, count));
            Write(outPath, name, path, seconds, false, fpsError, null, null, samples, "", []);
        }

        if (frames != null) { allFrames.AddRange(frames.Take()); frames.Dispose(); }
        var (fps, low) = BenchRule.Fps(allFrames);
        if (frames != null && fps == null) fpsError = "No frames were seen: it may not be a DirectX game, or it was minimized.";
        var (verdict, findings) = BenchRule.Analyze(samples, fps, low);
        Write(outPath, name, path, seconds, true, fpsError, fps, low, samples, verdict, findings);
        try { File.Delete(stop); } catch (IOException) { }
        return 0;
    }

    // Rewritten whole each second; a rename makes each version appear at once, never half-written.
    static void Write(string outPath, string name, string path, int seconds, bool done, string? fpsError, double? fps, double? low,
        List<BenchSample> samples, string verdict, List<BenchFinding> findings)
    {
        var tmp = outPath + ".tmp";
        using (var stream = File.Create(tmp))
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("app", name);
            w.WriteString("path", path);
            w.WriteNumber("seconds", seconds);
            w.WriteBoolean("done", done);
            w.WriteString("fpsError", fpsError);
            Num(w, "fps", fps);
            Num(w, "low", low);
            w.WriteString("verdict", verdict);
            w.WriteStartArray("findings");
            foreach (var f in findings)
            {
                w.WriteStartObject();
                w.WriteString("level", f.Level);
                w.WriteString("title", f.Title);
                w.WriteString("detail", f.Detail);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("samples");
            foreach (var s in samples)
            {
                w.WriteStartObject();
                w.WriteNumber("t", s.T);
                w.WriteNumber("cpu", Math.Round(s.Cpu, 3));
                w.WriteNumber("core", Math.Round(s.CpuCore, 3));
                Num(w, "perf", s.CpuPerf);
                w.WriteNumber("appCpu", Math.Round(s.AppCpu, 3));
                Num(w, "gpu", s.Gpu);
                Num(w, "appGpu", s.AppGpu);
                w.WriteNumber("mem", Math.Round(s.MemUsed, 2));
                w.WriteNumber("memTotal", Math.Round(s.MemTotal, 2));
                w.WriteNumber("appMem", Math.Round(s.AppMem, 2));
                Num(w, "cpuT", s.CpuTemp);
                Num(w, "gpuT", s.GpuTemp);
                Num(w, "fps", s.Frames);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        File.Move(tmp, outPath, true);
    }

    static void Num(Utf8JsonWriter w, string key, double? v)
    {
        if (v is { } x && double.IsFinite(x)) w.WriteNumber(key, Math.Round(x, 3)); else w.WriteNull(key);
    }

    [LibraryImport("ole32.dll")] private static partial int CoInitializeEx(nint reserved, uint coInit);
}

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
