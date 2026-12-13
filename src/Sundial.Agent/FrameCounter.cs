using System.Runtime.InteropServices;

namespace Sundial.Agent;

// Counts one process's frames from Windows' own present events, the way PresentMon does:
// every DirectX 10/11/12 frame logs a DXGI Present_Start, every DirectX 9 frame a D3D9 Present_Start.
// Start returns null with a reason when Windows won't allow it.
// shortcut: DirectX only; Vulkan and OpenGL games that don't present through DXGI show no FPS. Upgrade by adding DxgKrnl flip events.
public sealed unsafe class FrameCounter : IDisposable
{
    static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9"), D3d9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");

    static uint _pid;
    static readonly List<long> Frames = [];

    readonly Trace _trace;
    FrameCounter(Trace trace) => _trace = trace;

    public static FrameCounter? Start(int pid, out string? error)
    {
        _pid = (uint)pid;
        lock (Frames) Frames.Clear();
        var trace = Trace.Start("Sundial frame counter", [Dxgi, D3d9], &OnEvent, out var r);
        error = trace != null ? null : r == 5 ? "FPS needs admin rights, and the test ran without them." : $"Windows didn't start frame counting (error {r}).";
        return trace == null ? null : new FrameCounter(trace);
    }

    // Frame times so far (100 ns units, system time), taken out.
    public List<long> Take()
    {
        lock (Frames)
        {
            var list = new List<long>(Frames);
            Frames.Clear();
            return list;
        }
    }

    [UnmanagedCallersOnly]
    static void OnEvent(byte* rec)
    {
        // EVENT_HEADER: ProcessId at 12, TimeStamp at 16, ProviderId at 24, EventDescriptor.Id at 40.
        if (*(uint*)(rec + 12) != _pid) return;
        ushort id = *(ushort*)(rec + 40);
        var provider = *(Guid*)(rec + 24);
        if ((id == 42 && provider == Dxgi) || (id == 1 && provider == D3d9))
            lock (Frames) Frames.Add(*(long*)(rec + 16));
    }

    public void Dispose() => _trace.Dispose();
}
