using System.Runtime.InteropServices;

namespace Sundial.App;

// Windows' event logs, through the calls Windows has for them. Fields are read as they were written and by position:
// the finished message follows the display language, and on Windows 10 many of them have no names.
static unsafe partial class EventLog
{
    public delegate void Take(Entry e);

    // One event, valid only while it is handed over: nothing is copied until it is asked for.
    public readonly ref struct Entry(DateTime at, int id, Value* fields, int count)
    {
        public DateTime At => at;
        public int Id => id;
        public string Text(int i) => i < count && fields[i].Type == 1 && fields[i].Data != 0 ? new string((char*)fields[i].Data) : "";
        public uint Number(int i) => i < count && fields[i].Type == 8 ? (uint)fields[i].Data : 0;
        // What older programs attach after their texts.
        public ReadOnlySpan<byte> Bytes => count > 0 && fields[count - 1].Type == 14 ? new((byte*)fields[count - 1].Data, (int)fields[count - 1].Count) : default;
    }

    // Newest first, or only the oldest. A log that is missing, off or refused hands over nothing.
    public static void Read(string log, string query, Take take, bool oldest = false)
    {
        nint found = EvtQuery(0, log, query, oldest ? 0x101u : 0x201 /* a log by its name, newest first */);
        if (found == 0) return;
        nint system = EvtCreateRenderContext(0, 0, 1), user = EvtCreateRenderContext(0, 0, 2);
        const int Room = 1 << 16; // an event that needs more is none of the ones read here
        var head = (Value*)NativeMemory.Alloc(Room * 2);
        var fields = (Value*)((byte*)head + Room);
        var events = stackalloc nint[64];
        try
        {
            for (bool more = true; more && EvtNext(found, oldest ? 1 : 64, events, 5000, 0, out int got) != 0; more = !oldest)
                for (int i = 0; i < got; i++)
                {
                    bool read = EvtRender(system, events[i], 0, Room, head, out _, out _) != 0 & EvtRender(user, events[i], 0, Room, fields, out _, out int count) != 0;
                    EvtClose(events[i]);
                    if (read) take(new(DateTime.FromFileTime(head[8].Data), (ushort)head[2].Data, fields, count)); // 8 and 2: where Windows puts the time and the event's number
                }
        }
        finally
        {
            NativeMemory.Free(head);
            EvtClose(system);
            EvtClose(user);
            EvtClose(found);
        }
    }

    [StructLayout(LayoutKind.Sequential)] public struct Value { public long Data; public uint Count, Type; } // Type: 1 text, 8 a number, 14 bytes
    [LibraryImport("wevtapi.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint EvtQuery(nint session, string path, string query, uint flags);
    [LibraryImport("wevtapi.dll")] private static partial nint EvtCreateRenderContext(int count, nint paths, uint flags);
    [LibraryImport("wevtapi.dll")] private static partial int EvtNext(nint found, int size, nint* events, uint timeout, uint flags, out int got);
    [LibraryImport("wevtapi.dll")] private static partial int EvtRender(nint context, nint e, uint flags, int size, void* buffer, out int used, out int count);
    [LibraryImport("wevtapi.dll")] private static partial int EvtClose(nint handle);
}
