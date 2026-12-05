using static Sundial.Agent.Native;

namespace Sundial.Agent;

// A WMI query through raw COM (System.Management isn't AOT-friendly). Call from an MTA thread.
internal static unsafe class Wmi
{
    static Guid ClsidLocator = new("4590F811-1D3A-11D0-891F-00AA004B2E24"), IidLocator = new("DC12A687-737F-11CF-884D-00AA004B2E24");
    const int WBEM_FLAG_RETURN_IMMEDIATELY = 0x10, WBEM_FLAG_FORWARD_ONLY = 0x20, WBEM_INFINITE = -1;
    const ushort VT_I4 = 3, VT_R4 = 4, VT_R8 = 5, VT_BSTR = 8;

    // Each row: the requested properties (string, double or null). Null if the namespace isn't there (the program isn't running).
    public static List<Dictionary<string, object?>>? Query(string ns, string wql, params string[] props)
    {
        nint locator = 0, services = 0, items = 0;
        nint bNs = SysAllocString(ns), bLang = SysAllocString("WQL"), bQuery = SysAllocString(wql);
        try
        {
            fixed (Guid* c = &ClsidLocator, i = &IidLocator)
                if (CoCreateInstance(c, 0, 1 /* CLSCTX_INPROC_SERVER */, i, &locator) < 0) return null;
            var connect = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint, nint, int, nint, nint, nint*, int>)Slot(locator, 3);
            if (connect(locator, bNs, 0, 0, 0, 0, 0, 0, &services) < 0) return null;
            // Let WMI act as us on the call (impersonate), as every WMI client does.
            CoSetProxyBlanket(services, 10, 0, 0, 3, 3, 0, 0);
            var exec = (delegate* unmanaged[Stdcall]<nint, nint, nint, int, nint, nint*, int>)Slot(services, 20);
            if (exec(services, bLang, bQuery, WBEM_FLAG_FORWARD_ONLY | WBEM_FLAG_RETURN_IMMEDIATELY, 0, &items) < 0) return null;

            var rows = new List<Dictionary<string, object?>>();
            var v = stackalloc byte[24]; // one VARIANT, reused
            var next = (delegate* unmanaged[Stdcall]<nint, int, uint, nint*, uint*, int>)Slot(items, 4);
            while (true)
            {
                nint obj = 0;
                uint got = 0;
                if (next(items, WBEM_INFINITE, 1, &obj, &got) < 0 || got == 0) break;
                try
                {
                    var row = new Dictionary<string, object?>();
                    var get = (delegate* unmanaged[Stdcall]<nint, char*, int, void*, int*, int*, int>)Slot(obj, 4);
                    foreach (var p in props)
                    {
                        new Span<byte>(v, 24).Clear();
                        fixed (char* name = p)
                            if (get(obj, name, 0, v, null, null) < 0) { row[p] = null; continue; }
                        row[p] = *(ushort*)v switch
                        {
                            VT_BSTR => new string(*(char**)((byte*)v + 8)),
                            VT_R4 => (double)*(float*)((byte*)v + 8),
                            VT_R8 => *(double*)((byte*)v + 8),
                            VT_I4 => (double)*(int*)((byte*)v + 8),
                            _ => null,
                        };
                        VariantClear(v);
                    }
                    rows.Add(row);
                }
                finally { Release(obj); }
            }
            return rows;
        }
        finally
        {
            Release(items); Release(services); Release(locator);
            SysFreeString(bNs); SysFreeString(bLang); SysFreeString(bQuery);
        }
    }

    static nint Slot(nint com, int index) => (*(nint**)com)[index];

    static void Release(nint com)
    {
        if (com != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(com, 2))(com);
    }
}
