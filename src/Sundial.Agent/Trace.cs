using System.Runtime.InteropServices;

namespace Sundial.Agent;

// A live Windows event trace (ETW): starts a session, turns providers on and calls back for each event until disposed.
// Needs admin rights (or the Performance Log Users group): Start returns null and error 5 without them.
public sealed unsafe partial class Trace : IDisposable
{
    const int PropsSize = 120 + 512, LogFileSize = 448; // EVENT_TRACE_PROPERTIES + room for the name; EVENT_TRACE_LOGFILEW (x64)

    readonly byte* _props;
    readonly nint _name;
    ulong _session, _trace;
    Thread? _thread;

    Trace(string name) { _props = (byte*)NativeMemory.AllocZeroed(PropsSize); _name = Marshal.StringToHGlobalUni(name); }

    public static Trace? Start(string name, Guid[] providers, delegate* unmanaged<byte*, void> onEvent, out uint error)
    {
        var t = new Trace(name);
        error = StartTraceW(out t._session, name, t.Props());
        if (error == 183) // ERROR_ALREADY_EXISTS: left over from a run that didn't stop cleanly
        {
            ControlTraceW(0, name, t.Props(), 1);
            error = StartTraceW(out t._session, name, t.Props());
        }
        if (error != 0)
        {
            t._session = 0;
            t.Dispose();
            return null;
        }
        foreach (var g in providers)
        {
            var guid = g;
            EnableTraceEx2(t._session, &guid, 1 /* enable */, 5 /* verbose */, 0, 0, 0, null);
        }

        var log = (byte*)NativeMemory.AllocZeroed(LogFileSize);
        *(nint*)(log + 8) = t._name; // LoggerName
        *(uint*)(log + 28) = 0x100 | 0x10000000; // ProcessTraceMode: REAL_TIME | EVENT_RECORD
        *(delegate* unmanaged<byte*, void>*)(log + 424) = onEvent; // EventRecordCallback
        t._trace = OpenTraceW(log);
        error = t._trace == ulong.MaxValue ? (uint)Marshal.GetLastSystemError() : 0;
        NativeMemory.Free(log);
        if (t._trace == ulong.MaxValue)
        {
            t.Dispose();
            return null;
        }
        var trace = t._trace;
        t._thread = new Thread(() => Process(trace)) { IsBackground = true, Name = "trace" };
        t._thread.Start();
        return t;
    }

    static void Process(ulong trace) => ProcessTrace(&trace, 1, null, null); // returns when the session stops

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
