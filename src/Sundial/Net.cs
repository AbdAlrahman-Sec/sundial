using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Sundial.App;

// Loss is a share (0..1); times are milliseconds.
public sealed record PingStats(double Median, double Jitter, double Loss);
public sealed record WifiInfo(int Signal, string? Band);
// Router null: it doesn't answer pings (some don't). Down/Up in Mbps, null when the speed server couldn't be reached.
public sealed record NetCheck(bool Wifi, double LinkMbps, WifiInfo? WifiInfo, bool Vpn, PingStats? Router, PingStats? Internet,
    double? DnsMs, double? Down, double? Up, double? BusyPing, double UsedMb);
public sealed record NetApp(int Pid, int Connections, List<string> Remotes);

// The Network page's checks. Nothing here runs until the user clicks: the speed test is the only thing that talks to an outside server
// (Cloudflare's public speed test), besides pings to 1.1.1.1 and a few DNS lookups.
public static partial class Net
{
    static readonly IPAddress Outside = IPAddress.Parse("1.1.1.1");
    const string SpeedServer = "https://speed.cloudflare.com/";

    public static async Task<NetCheck?> RunAsync(Action<string> status)
    {
        if (Link() is not { } link) return null; // no network at all
        var radio = Radio(link.Adapter);
        bool wifi = radio != null;
        status(wifi ? "Checking your Wi-Fi and router" : "Checking your router");
        var router = await PingAsync(link.Gateway, 20);
        if (router.Loss >= 1) router = null;
        status("Checking the way to the internet");
        var internet = await PingAsync(Outside, 20);
        status("Checking how fast sites are looked up");
        var dns = await Task.Run(DnsMs);

        using var stop = new CancellationTokenSource();
        var busy = BusyPingAsync(stop.Token);
        var (down, downBytes) = await TransferAsync(false, m => status($"Download speed: {Speed(m)}"));
        stop.Cancel();
        var busyPing = await busy;
        var (up, upBytes) = await TransferAsync(true, m => status($"Upload speed: {Speed(m)}"));

        return new(wifi, link.Adapter.Speed / 1e6, radio is { } id ? Wifi(id) : null, link.Vpn, router,
            internet.Loss >= 1 ? null : internet, dns, down, up, down == null ? null : busyPing, (downBytes + upBytes) / 1e6);
    }

    public static string Speed(double mbps) => mbps >= 10 ? $"{mbps:0} Mbps" : $"{mbps:0.0} Mbps";

    // What the numbers mean, the likeliest cause first: your Wi-Fi, then the router, then the provider. Pure, so it is easy to test.
    public static (string Verdict, List<(string Level, string Title, string Detail)> Findings) Judge(NetCheck c)
    {
        var f = new List<(string Level, string Title, string Detail)>();
        if (c.Internet == null && c.Down == null)
        {
            f.Add(c.Router != null
                ? ("warn", "Your router works, but the internet doesn't", "The connection to your router is fine, so the problem is after it. Restart the router or modem. If that doesn't help, call your provider.")
                : ("warn", "No internet connection", "Neither your router nor the internet answered. Check the cable or Wi-Fi, then restart the router."));
            return (f[0].Title, f);
        }

        bool weak = c.WifiInfo is { Signal: < 50 };
        if (weak) f.Add(("warn", "Your Wi-Fi signal is weak", $"It's at {c.WifiInfo!.Signal}%. Move closer to the router, or use a cable."));

        bool home = c.Router is { } r && (r.Median > 15 || r.Jitter > 15 || r.Loss >= 0.1);
        if (home) f.Add(("warn", "The slow part is inside your home", $"Your own router took {Ms(c.Router!.Median)} to answer{Lost(c.Router)}. It should take a few. "
            + (c.Wifi ? "Wi-Fi is the usual cause: move closer, or use a cable." : "Try another cable or port, and restart the router.")));

        if (c.Internet is { } i && (i.Median > 100 || i.Jitter > 30 || i.Loss >= 0.1))
        {
            var what = $"The internet took {Ms(i.Median)} to answer{Lost(i)}. ";
            if (c.Vpn) f.Add(("warn", "Your VPN may be slowing you down", what + "Turn the VPN off and check again to compare."));
            else if (!home) f.Add(c.Router != null
                ? ("warn", "The slow part is after your router", what + "Your router answers quickly, so it's likely your provider or the line.")
                : ("warn", "The internet is slow to answer", what + "Your router doesn't answer pings, so Sundial can't tell whether it's your home network or your provider."));
        }

        if (c.Down is { } d)
        {
            if (!c.Wifi && c.LinkMbps is > 0 and <= 100 && d > c.LinkMbps * 0.8)
                f.Add(("limit", "Your cable connection is capped at 100 Mbps", "The download ran as fast as the cable link allows. An older cable (below Cat 5e) or router port is often why."));
            else if (c.Wifi && c.LinkMbps > 0 && d > c.LinkMbps * 0.5 && d < 300) // above that, nobody is held back by it
                f.Add(("limit", "Your Wi-Fi link is the limit", $"The link runs at {c.LinkMbps:0} Mbps, and real downloads reach about half of that. "
                    + (c.WifiInfo?.Band == "2.4 GHz" ? "You're on 2.4 GHz: switching to the router's 5 GHz network should be faster." : "A cable or a spot closer to the router would be faster.")));
            else if (d < 10)
                f.Add(("warn", "Downloads are slow", $"{Speed(d)} is tight for HD video and slow for game downloads. Check whether something else is downloading, then compare with the speed you pay for."));
        }

        if (c.BusyPing is { } b && c.Internet is { } idle && b - idle.Median > 60)
            f.Add(("warn", "Games and calls will lag during downloads", $"The answer time went from {Ms(idle.Median)} to {Ms(b)} while downloading. Turning on QoS or SQM in the router's settings fixes this."));

        if (c.DnsMs is > 60)
            f.Add(("warn", "Sites are slow to start loading", $"Looking up a site's address takes {Ms(c.DnsMs.Value)}. A faster DNS server, like 1.1.1.1 or 8.8.8.8, helps."));
        if (c.Down == null)
            f.Add(("note", "The speed test didn't run", "The speed test server didn't answer. The other checks still count."));

        if (f.All(x => x.Level == "note")) f.Add(("ok", "Your connection is steady", "Nothing between this PC, your router and the internet looks slow."));
        var main = f.FirstOrDefault(x => x.Level == "warn") is { Title: not null } w ? w : f.FirstOrDefault(x => x.Level == "limit") is { Title: not null } l ? l : f.First(x => x.Level == "ok");
        return (main.Title, f);
    }

    static string Lost(PingStats p) => p.Loss > 0 ? $" and lost {p.Loss * 100:0}% of the pings" : "";
    public static string Ms(double ms) => ms < 1 ? "under 1 ms" : $"{ms:0} ms";

    // ---- The connection in use ----

    // The real adapter and its router. A VPN sits on top of it as an adapter of its own, which then carries the traffic.
    static (NetworkInterface Adapter, IPAddress Gateway, bool Vpn)? Link()
    {
        IPAddress? local = null;
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(Outside, 53); // sends nothing: only asks Windows which adapter it would use
            local = (s.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException) { }

        static IPAddress? Gateway(NetworkInterface n) => n.GetIPProperties().GatewayAddresses.Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
        var real = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && Gateway(n) != null
                && n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet)
            .OrderBy(n => n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)).ToList();
        var used = real.FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(local)));
        var adapter = used ?? real.FirstOrDefault();
        return adapter == null ? null : (adapter, Gateway(adapter)!, local != null && used == null);
    }

    // The Wi-Fi adapter carrying this connection, null on a cable. A Hyper-V switch on top of Wi-Fi poses as a cable, so then ask for the connected Wi-Fi.
    // shortcut: a Hyper-V switch on a cable while Wi-Fi is connected too reads as Wi-Fi; match the switch to its adapter if that ever matters.
    static unsafe Guid? Radio(NetworkInterface n)
    {
        if (n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) return Guid.Parse(n.Id);
        if (!n.Description.Contains("Hyper-V") || WlanOpenHandle(2, 0, out _, out var h) != 0) return null;
        try
        {
            if (WlanEnumInterfaces(h, 0, out var list) != 0) return null;
            try
            {
                // WLAN_INTERFACE_INFO is 532 bytes: GUID first, state at 528 (1 = connected).
                for (int i = 0, count = *(int*)list; i < count; i++)
                    if (*(int*)(list + 8 + i * 532 + 528) == 1) return *(Guid*)(list + 8 + i * 532);
                return null;
            }
            finally { WlanFreeMemory(list); }
        }
        finally { WlanCloseHandle(h, 0); }
    }

    // Signal and band. Null when Windows won't say (recent versions want the location permission for this).
    static unsafe WifiInfo? Wifi(Guid adapter)
    {
        if (WlanOpenHandle(2, 0, out _, out var h) != 0) return null;
        try
        {
            // WLAN_CONNECTION_ATTRIBUTES: BSSID at 560, signal quality (0-100) at 576.
            if (WlanQueryInterface(h, &adapter, 7, 0, out var size, out var data, 0) != 0) return null;
            int signal;
            var bssid = new byte[6];
            try
            {
                if (size < 580) return null;
                signal = *(int*)(data + 576);
                Marshal.Copy(data + 560, bssid, 0, 6);
            }
            finally { WlanFreeMemory(data); }

            string? band = null;
            if (WlanGetNetworkBssList(h, &adapter, 0, 3, 0, 0, out var list) == 0)
                try
                {
                    // WLAN_BSS_ENTRY is 360 bytes: BSSID at 40, center frequency in kHz at 92.
                    for (int i = 0, n = *(int*)(list + 4); i < n; i++)
                    {
                        var e = (byte*)list + 8 + i * 360;
                        if (!new ReadOnlySpan<byte>(e + 40, 6).SequenceEqual(bssid)) continue;
                        band = *(uint*)(e + 92) switch { < 3_000_000 => "2.4 GHz", < 5_925_000 => "5 GHz", _ => "6 GHz" };
                        break;
                    }
                }
                finally { WlanFreeMemory(list); }
            return new(signal, band);
        }
        finally { WlanCloseHandle(h, 0); }
    }

    // ---- Answer times ----

    static async Task<PingStats> PingAsync(IPAddress to, int count)
    {
        var times = new List<double>();
        for (int i = 0; i < count; i++)
        {
            if (await PingOnce(to) is { } ms) times.Add(ms);
            else if (i == 4 && times.Count == 0) break; // it isn't going to answer
            await Task.Delay(50);
        }
        return Stats(times, count);
    }

    public static PingStats Stats(List<double> times, int sent) => times.Count == 0 ? new(0, 0, 1)
        : new(Median(times), times.Zip(times.Skip(1), (a, b) => Math.Abs(a - b)).DefaultIfEmpty(0).Average(), 1 - times.Count / (double)sent);

    static double Median(List<double> v) => v.Order().ElementAt(v.Count / 2);

    static async Task<double?> PingOnce(IPAddress to)
    {
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync(to, 1000);
            return r.Status == IPStatus.Success ? r.RoundtripTime : null;
        }
        catch (PingException) { return null; }
    }

    // Answer time while the line is full: what a game feels when someone else downloads.
    static async Task<double?> BusyPingAsync(CancellationToken stop)
    {
        var times = new List<double>();
        try
        {
            await Task.Delay(1500, stop); // let the download get up to speed
            while (!stop.IsCancellationRequested)
            {
                if (await PingOnce(Outside) is { } ms) times.Add(ms);
                await Task.Delay(100, stop);
            }
        }
        catch (OperationCanceledException) { }
        return times.Count < 3 ? null : Median(times);
    }

    // Well-known names, past Windows' own cache, so this times the DNS server.
    static double? DnsMs()
    {
        var times = new List<double>();
        foreach (var name in new[] { "google.com", "wikipedia.org", "github.com", "microsoft.com", "cloudflare.com" })
        {
            var t = Stopwatch.GetTimestamp();
            if (DnsQuery_W(name, 1, 8 /* bypass cache */, 0, out var records, 0) != 0) continue;
            times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            DnsFree(records, 1);
        }
        return times.Count == 0 ? null : Median(times);
    }

    // ---- Speed ----

    // Four connections at once for up to 8 seconds, or until the data cap: a fast line doesn't need more to be measured.
    static async Task<(double? Mbps, long Bytes)> TransferAsync(bool up, Action<double> progress)
    {
        long cap = up ? 200_000_000 : 400_000_000, bytes = 0;
        using var http = new HttpClient();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        void Count(int n) { if (Interlocked.Add(ref bytes, n) >= cap) stop.Cancel(); }

        async Task Worker()
        {
            try
            {
                var buf = new byte[65536];
                while (true)
                    if (up)
                    {
                        using var r = await http.PostAsync(SpeedServer + "__up", new Upload(10_000_000, Count), stop.Token);
                        r.EnsureSuccessStatusCode();
                    }
                    else
                    {
                        using var r = await http.GetAsync(SpeedServer + "__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, stop.Token);
                        r.EnsureSuccessStatusCode();
                        using var s = await r.Content.ReadAsStreamAsync(stop.Token);
                        while (await s.ReadAsync(buf, stop.Token) is > 0 and var n) Count(n);
                    }
            }
            catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException) { } // time's up, or the server had enough
        }

        var watch = Stopwatch.StartNew();
        var all = Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(Worker)));
        long from = 0;
        double fromT = 0, mbps = 0;
        while (!all.IsCompleted)
        {
            await Task.WhenAny(all, Task.Delay(250));
            var (now, t) = (Interlocked.Read(ref bytes), watch.Elapsed.TotalSeconds);
            if (fromT == 0 && t >= 1.2) (from, fromT) = (now, t); // the slow start doesn't count
            else if (now > from && t > fromT) progress(mbps = (now - from) * 8 / 1e6 / (t - fromT));
        }
        return (bytes > 0 && mbps > 0 ? mbps : null, bytes);
    }

    sealed class Upload(int size, Action<int> count) : HttpContent
    {
        static readonly byte[] Chunk = Make();
        static byte[] Make() { var b = new byte[65536]; Random.Shared.NextBytes(b); return b; }

        protected override Task SerializeToStreamAsync(Stream s, TransportContext? c) => SerializeToStreamAsync(s, c, default);
        protected override async Task SerializeToStreamAsync(Stream s, TransportContext? c, CancellationToken stop)
        {
            for (int left = size; left > 0;)
            {
                int n = Math.Min(left, Chunk.Length);
                await s.WriteAsync(Chunk.AsMemory(0, n), stop);
                count(n);
                left -= n;
            }
        }
        protected override bool TryComputeLength(out long length) { length = size; return true; }
    }

    // ---- Which programs are connected ----

    // Open TCP connections to addresses outside the home network, per process. No admin needed.
    // TCP only: UDP (video, calls) has no connections to list, and shows up once speeds are on.
    public static unsafe List<NetApp> Connected()
    {
        var list = new List<(int Pid, IPEndPoint Remote)>();
        foreach (var (v6, size) in new[] { (false, 24), (true, 56) })
        {
            uint bytes = 0;
            GetExtendedTcpTable(null, ref bytes, 0, v6 ? 23u : 2u, 4 /* connections with their process */, 0);
            var buf = new byte[bytes + 4096]; // room for connections opened since
            bytes = (uint)buf.Length;
            fixed (byte* p = buf)
            {
                if (GetExtendedTcpTable(p, ref bytes, 0, v6 ? 23u : 2u, 4, 0) != 0) continue;
                for (int i = 0, n = *(int*)p; i < n; i++)
                {
                    var row = p + 4 + i * size;
                    int state = *(int*)(v6 ? row + 48 : row), pid = *(int*)(v6 ? row + 52 : row + 20);
                    var addr = new ReadOnlySpan<byte>(v6 ? row + 24 : row + 12, v6 ? 16 : 4);
                    var port = v6 ? row + 44 : row + 16; // network byte order
                    if (state == 5 && Address.IsOutside(addr)) list.Add((pid, new(new IPAddress(addr), port[0] << 8 | port[1])));
                }
            }
        }
        return list.GroupBy(x => x.Pid).Select(g => new NetApp(g.Key, g.Count(), g.Select(x => x.Remote.ToString()).Distinct().ToList())).ToList();
    }

    // One line from the agent's network meter: each program's speed over the last second, in Mbps.
    public static Dictionary<int, (double Down, double Up)> Speeds(string line)
    {
        var parts = line.Split(' ');
        var speeds = new Dictionary<int, (double, double)>();
        if (!double.TryParse(parts[0], out var ms) || ms <= 0) return speeds;
        foreach (var p in parts.Skip(1))
            if (p.Split(':') is [var a, var d, var u] && uint.TryParse(a, out var pid) && long.TryParse(d, out var down) && long.TryParse(u, out var up))
            {
                int id = pid > int.MaxValue ? 4 : (int)pid; // traffic Windows doesn't tie to a program: System
                var had = speeds.GetValueOrDefault(id);
                speeds[id] = (had.Item1 + down * 8 / 1000d / ms, had.Item2 + up * 8 / 1000d / ms);
            }
        return speeds;
    }

    [LibraryImport("iphlpapi.dll")] private static unsafe partial uint GetExtendedTcpTable(byte* table, ref uint size, int order, uint family, int tableClass, uint reserved);
    [LibraryImport("dnsapi.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int DnsQuery_W(string name, ushort type, uint options, nint extra, out nint records, nint reserved);
    [LibraryImport("dnsapi.dll")] private static partial void DnsFree(nint data, int type);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanOpenHandle(uint version, nint reserved, out uint negotiated, out nint handle);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanCloseHandle(nint handle, nint reserved);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanEnumInterfaces(nint handle, nint reserved, out nint list);
    [LibraryImport("wlanapi.dll")] private static unsafe partial uint WlanQueryInterface(nint handle, Guid* adapter, int opcode, nint reserved, out uint size, out nint data, nint type);
    [LibraryImport("wlanapi.dll")] private static unsafe partial uint WlanGetNetworkBssList(nint handle, Guid* adapter, nint ssid, int bssType, int security, nint reserved, out nint list);
    [LibraryImport("wlanapi.dll")] private static partial void WlanFreeMemory(nint memory);
}
