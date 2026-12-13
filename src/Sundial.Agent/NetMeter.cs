using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace Sundial.Agent;

// How much each program downloads and uploads, for the Network page: "Sundial.Agent.exe --net <pipe>", started elevated by the dashboard.
// Counts Windows' own network events (TCP and UDP) and sends one line a second: "<ms> <pid>:<down bytes>:<up bytes> ...", or "error <code>".
// It ends as soon as the dashboard closes its end of the pipe.
public static unsafe class NetMeter
{
    static readonly Guid KernelNetwork = new("7DD42A49-5329-4832-8DFD-43D979153A88");
    static readonly Dictionary<uint, (long Down, long Up)> Bytes = [];

    public static int Run(string pipeName)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            pipe.Connect(5000);
            using var trace = Trace.Start("Sundial network meter", [KernelNetwork], &OnEvent, out var error);
            using var w = new StreamWriter(pipe) { AutoFlush = true };
            if (trace == null) { w.WriteLine($"error {error}"); return 1; }
            var line = new StringBuilder();
            for (var t = Stopwatch.GetTimestamp(); ;)
            {
                Thread.Sleep(1000);
                var now = Stopwatch.GetTimestamp();
                line.Clear().Append((long)Stopwatch.GetElapsedTime(t, now).TotalMilliseconds);
                t = now;
                lock (Bytes)
                {
                    foreach (var (pid, b) in Bytes) line.Append($" {pid}:{b.Down}:{b.Up}");
                    Bytes.Clear();
                }
                w.WriteLine(line); // throws once the dashboard is gone
            }
        }
        catch (Exception e) when (e is IOException or TimeoutException) { return 0; }
    }

    [UnmanagedCallersOnly]
    static void OnEvent(byte* rec)
    {
        // EVENT_RECORD: EventDescriptor.Id at 40, UserDataLength at 86, UserData at 96.
        if (Read(*(ushort*)(rec + 40), new(*(byte**)(rec + 96), *(ushort*)(rec + 86))) is not { } e) return;
        lock (Bytes)
        {
            ref var b = ref CollectionsMarshal.GetValueRefOrAddDefault(Bytes, e.Pid, out _);
            if (e.Down) b.Down += e.Size; else b.Up += e.Size;
        }
    }

    // Data sent or received: process, size, then both addresses. Null for other events and for traffic that stays at home.
    public static (uint Pid, uint Size, bool Down)? Read(ushort id, ReadOnlySpan<byte> data)
    {
        // TCP then UDP, IPv4 then IPv6.
        if (id is not (10 or 11 or 26 or 27 or 42 or 43 or 58 or 59)) return null;
        int len = id is 10 or 11 or 42 or 43 ? 4 : 16;
        if (data.Length < 8 + len * 2 || !Address.IsOutside(data.Slice(8, len)) && !Address.IsOutside(data.Slice(8 + len, len))) return null;
        return (BinaryPrimitives.ReadUInt32LittleEndian(data), BinaryPrimitives.ReadUInt32LittleEndian(data[4..]), id is 11 or 27 or 43 or 59);
    }
}
