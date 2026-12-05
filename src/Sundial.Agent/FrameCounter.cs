using System.Runtime.InteropServices;

namespace Sundial.Agent;

// Counts one process's frames from Windows' own present events (Event Tracing for Windows), the way PresentMon does:
// every DirectX 10/11/12 frame logs a DXGI Present_Start, every DirectX 9 frame a D3D9 Present_Start.
// A real-time trace session needs admin rights (or the Performance Log Users group); Start returns null with a reason if not.
// shortcut: DirectX only; Vulkan and OpenGL games that don't present through DXGI show no FPS. Upgrade by adding DxgKrnl flip events.
public sealed unsafe partial class FrameCounter : IDisposable
{
    static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9"), D3d9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    const string Name = "Sundial frame counter";
    const int PropsSize = 120 + 512, LogFileSize = 448; // EVENT_TRACE_PROPERTIES + room for the name; EVENT_TRACE_LOGFILEW (x64)

    static uint _pid;
    static readonly List<long> Frames = [];

    readonly byte* _props;
    readonly nint _name;
    ulong _session, _trace;
    Thread? _thread;

    FrameCounter() { _props = (byte*)NativeMemory.AllocZeroed(PropsSize); _name = Marshal.StringToHGlobalUni(Name); }

    public static FrameCounter? Start(int pid, out string? error)
    {
        _pid = (uint)pid;
        lock (Frames) Frames.Clear();
        var fc = new FrameCounter();
        uint r = StartTraceW(out fc._session, Name, fc.Props());
        if (r == 183) // ERROR_ALREADY_EXISTS: left over from a test that didn't stop cleanly
        {
            ControlTraceW(0, Name, fc.Props(), 1);
            r = StartTraceW(out fc._session, Name, fc.Props());
        }
        if (r != 0)
        {
            error = r == 5 ? "FPS needs admin rights, and the test ran without them." : $"Windows didn't start frame counting (error {r}).";
            fc.Dispose();
            return null;
        }
        foreach (var g in new[] { Dxgi, D3d9 })
        {
            var guid = g;
            EnableTraceEx2(fc._session, &guid, 1 /* enable */, 5 /* verbose */, 0, 0, 0, null);
        }

        var log = (byte*)NativeMemory.AllocZeroed(LogFileSize);
        *(nint*)(log + 8) = fc._name; // LoggerName
        *(uint*)(log + 28) = 0x100 | 0x10000000; // ProcessTraceMode: REAL_TIME | EVENT_RECORD
        *(delegate* unmanaged<byte*, void>*)(log + 424) = &OnEvent; // EventRecordCallback
        fc._trace = OpenTraceW(log);
        NativeMemory.Free(log);
        if (fc._trace == ulong.MaxValue)
        {
            error = "Windows didn't open the frame events.";
            fc.Dispose();
            return null;
        }
        var trace = fc._trace;
        fc._thread = new Thread(() => Process(trace)) { IsBackground = true, Name = "frames" };
        fc._thread.Start();
        error = null;
        return fc;
    }

    static void Process(ulong trace) => ProcessTrace(&trace, 1, null, null); // returns when the session stops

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

    byte* Props()
    {
        NativeMemory.Clear(_props, PropsSize);
        *(uint*)_props = PropsSize;           // Wnode.BufferSize
        *(uint*)(_props + 40) = 1;            // Wnode.ClientContext: QPC timestamps
        *(uint*)(_props + 44) = 0x20000;      // Wnode.Flags: WNODE_FLAG_TRACED_GUID
        *(uint*)(_props + 64) = 0x100;        // LogFileMode: EVENT_TRACE_REAL_TIME_MODE
        *(uint*)(_props + 68) = 1;            // FlushTimer: deliver every second
        *(uint*)(_props + 116) = 120;         // LoggerNameOffset
        return _props;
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

    public void Dispose()
    {
        if (_session != 0) { ControlTraceW(_session, null, Props(), 1); _session = 0; } // stop: ProcessTrace returns
        if (_trace != 0 && _trace != ulong.MaxValue) { CloseTrace(_trace); _trace = 0; }
        _thread?.Join(2000);
        NativeMemory.Free(_props);
        Marshal.FreeHGlobal(_name);
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint StartTraceW(out ulong handle, string name, byte* props);
    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint ControlTraceW(ulong handle, string? name, byte* props, uint code);
    [LibraryImport("advapi32.dll")] private static partial uint EnableTraceEx2(ulong handle, Guid* provider, uint code, byte level, ulong any, ulong all, uint timeout, void* parameters);
    [LibraryImport("advapi32.dll")] private static partial ulong OpenTraceW(byte* logfile);
    [LibraryImport("advapi32.dll")] private static partial uint ProcessTrace(ulong* handles, uint count, void* start, void* end);
    [LibraryImport("advapi32.dll")] private static partial uint CloseTrace(ulong handle);
}
