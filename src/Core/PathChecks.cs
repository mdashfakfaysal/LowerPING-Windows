using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LowerPING;

public static class PathChecks
{
    public static async Task TraceAsync(IPAddress target, IProgress<string> progress, CancellationToken ct)
    {
        if (!Network.IsProbeTarget(target)) throw new ArgumentException("Use a unicast reference IP.");
        using var ping = new Ping();
        for (int hop = 1; hop <= 24; hop++)
        {
            ct.ThrowIfCancellationRequested();
            long start = Stopwatch.GetTimestamp();
            var reply = await TryPing(ping, target, new byte[16], new PingOptions(hop, false), ct);
            string detail = reply?.Status switch
            {
                IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimeExceeded when reply.Address is { } address && Network.IsProbeTarget(address)
                    => $"{address} · observed {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms · {reply.Status}",
                IPStatus.Success => "Destination replied.",
                _ => reply?.Status.ToString() ?? "ICMP unavailable"
            };
            progress.Report($"{hop,2}  {detail}");
            if (reply?.Status == IPStatus.Success) return;
        }
        progress.Report("Stopped at 24 hops.");
    }

    public static async Task<string> MtuAsync(IPAddress target, int interfaceMtu, CancellationToken ct)
    {
        if (!Network.IsProbeTarget(target) || target.AddressFamily != AddressFamily.InterNetwork || interfaceMtu < 576)
            return "Bounded IPv4 don't-fragment probe unavailable on this route.";
        int maximum = Math.Min(interfaceMtu, 9000);
        using var ping = new Ping();
        var flags = new PingOptions(64, true);
        var small = await TryPing(ping, target, new byte[548], flags, ct);
        if (small?.Status != IPStatus.Success) return "Path MTU inconclusive. A 576-byte IPv4 ICMP packet received no successful reply.";
        int low = 576, high = maximum;
        bool silent = false;
        while (low < high)
        {
            int size = low + (high - low + 1) / 2;
            var reply = await TryPing(ping, target, new byte[size - 28], flags, ct);
            if (reply?.Status == IPStatus.Success) low = size;
            else if (reply?.Status == IPStatus.PacketTooBig) high = size - 1;
            else
            {
                silent = true;
                break;
            }
        }
        return silent ? $"IPv4 MTU lower bound {low} bytes. A larger probe was inconclusive because the expected reply or fragmentation message was absent." :
            low == maximum ? $"IPv4 don't-fragment echo succeeded at the {maximum}-byte test ceiling." :
            $"Largest successful IPv4 don't-fragment echo was {low} bytes before a fragmentation-needed response.";
    }

    private static async Task<PingReply?> TryPing(Ping ping, IPAddress target, byte[] data, PingOptions options, CancellationToken ct)
    {
        try { return await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(650), data, options, ct); }
        catch (PingException) { return null; }
    }
}
