using System.Diagnostics;
using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace LowerPING;

public record Adapter(Guid Id, int Index, int Index6, string Name, string Description, string Type, string Status,
    long LinkBits, int Mtu, int Mtu6, string Addresses, string Gateways, string Dns, long Received, long Sent, long Errors, long Discards);

public record NetworkPath(string Target, Adapter Adapter, string? Gateway, string? Source = null);

public static partial class Network
{
    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetBestInterfaceEx(byte[] address, out uint index);

    [LibraryImport("iphlpapi.dll")]
    private static unsafe partial uint GetBestRoute2(nint luid, uint index, nint source, byte* address, uint options, byte* route, byte* chosenSource);

    public static Adapter[] Discover() => NetworkInterface.GetAllNetworkInterfaces().Select(Read).ToArray();

    private static Adapter Read(NetworkInterface adapter)
    {
        var ip = adapter.GetIPProperties();
        var ipv4 = Try(ip.GetIPv4Properties);
        var ipv6 = Try(ip.GetIPv6Properties);
        var stats = Try(adapter.GetIPStatistics);
        return new(Guid.Parse(adapter.Id), ipv4?.Index ?? -1, ipv6?.Index ?? -1, adapter.Name, adapter.Description,
            adapter.NetworkInterfaceType.ToString(), adapter.OperationalStatus.ToString(), Math.Max(0, adapter.Speed), ipv4?.Mtu ?? 0, ipv6?.Mtu ?? 0,
            string.Join(", ", ip.UnicastAddresses.Select(x => $"{x.Address}/{x.PrefixLength}")),
            string.Join(", ", ip.GatewayAddresses.Select(x => x.Address)), string.Join(", ", ip.DnsAddresses),
            stats?.BytesReceived ?? -1, stats?.BytesSent ?? -1, stats is null ? -1 : stats.IncomingPacketsWithErrors + stats.OutgoingPacketsWithErrors,
            stats is null ? -1 : stats.IncomingPacketsDiscarded + stats.OutgoingPacketsDiscarded);
    }

    private static T? Try<T>(Func<T> read) where T : class
    {
        try { return read(); }
        catch (NetworkInformationException) { return null; }
    }

    public static int BestInterface(IPAddress address)
    {
        var buffer = SocketAddressFor(address);
        return GetBestInterfaceEx(buffer, out var index) == 0 ? (int)index : -1;
    }

    private static byte[] SocketAddressFor(IPAddress address)
    {
        var endpoint = new IPEndPoint(address, 0).Serialize();
        var buffer = new byte[28]; // SOCKADDR_INET overlays the 16-byte IPv4 and 28-byte IPv6 forms.
        endpoint.Buffer.Span[..endpoint.Size].CopyTo(buffer);
        return buffer;
    }

    public static bool IsProbeTarget(IPAddress address) => !IPAddress.IsLoopback(address) && !address.IsIPv4MappedToIPv6 &&
        !address.IsIPv6Multicast && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any) &&
        (address.AddressFamily != AddressFamily.InterNetwork || address.GetAddressBytes()[0] is > 0 and < 224);

    public static NetworkPath? Path(IPAddress target) => Resolve(target)?.Path;

    internal static (NetworkPath Path, NetworkInterface Interface)? Resolve(IPAddress target)
    {
        int index = BestInterface(target);
        if (index <= 0) return null;
        bool v4 = target.AddressFamily == AddressFamily.InterNetwork;
        // Match on index first. Reading every adapter's details and counters costs several times more.
        var match = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => x.OperationalStatus == OperationalStatus.Up &&
            (v4 ? Try(x.GetIPProperties().GetIPv4Properties)?.Index : Try(x.GetIPProperties().GetIPv6Properties)?.Index) == index);
        if (match is null) return null;
        var (gateway, source) = Route(target, index);
        return (new(target.ToString(), Read(match), gateway, source), match);
    }

    internal static (string? Gateway, string? Source) Route(IPAddress target, int index)
    {
        var (next, source) = RouteDetails(target, index);
        return (next is not null && IsProbeTarget(next) && BestInterface(next) == index ? next.ToString() : null, source?.ToString());
    }

    internal static Adapter WithCounters(Adapter adapter, IPInterfaceStatistics stats) => adapter with
    {
        Received = stats.BytesReceived, Sent = stats.BytesSent,
        Errors = stats.IncomingPacketsWithErrors + stats.OutgoingPacketsWithErrors,
        Discards = stats.IncomingPacketsDiscarded + stats.OutgoingPacketsDiscarded
    };

    private static unsafe (IPAddress? NextHop, IPAddress? Source) RouteDetails(IPAddress target, int index)
    {
        // MIB_IPFORWARD_ROW2 is 104 bytes with the SOCKADDR_INET next-hop member at offset 44 on x64.
        Span<byte> row = stackalloc byte[104];
        Span<byte> source = stackalloc byte[28];
        fixed (byte* destination = SocketAddressFor(target), result = row, bestSource = source)
            if (GetBestRoute2(0, (uint)index, 0, destination, 0, result, bestSource) != 0) return (null, null);
        return (ReadAddress(row[44..72], index), ReadAddress(source, index));
    }

    private static IPAddress? ReadAddress(ReadOnlySpan<byte> address, int index) => BinaryPrimitives.ReadUInt16LittleEndian(address) switch
    {
        (ushort)AddressFamily.InterNetwork => new IPAddress(address[4..8]),
        (ushort)AddressFamily.InterNetworkV6 => ScopedAddress(address, index),
        _ => null
    };

    private static IPAddress ScopedAddress(ReadOnlySpan<byte> address, int index)
    {
        var ip = new IPAddress(address[8..24], BinaryPrimitives.ReadUInt32LittleEndian(address[24..28]));
        if (ip.IsIPv6LinkLocal && ip.ScopeId == 0) ip.ScopeId = index;
        return ip;
    }
}

/// <summary>
/// Repeated path readings for the live view. Route and counters are read every time. Adapter details are reused until the
/// route changes, Windows reports an address change, or five seconds pass.
/// </summary>
public sealed class PathReader(IPAddress target)
{
    private static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(5);
    private (NetworkPath Path, NetworkInterface Interface)? known;
    private int knownIndex;
    private long readAt;
    private volatile bool stale;

    public void Invalidate() => stale = true;

    public NetworkPath? Read()
    {
        int index = Network.BestInterface(target);
        if (!stale && known is { } previous && index == knownIndex && Stopwatch.GetElapsedTime(readAt) < MaximumAge &&
            Network.Route(target, index) == (previous.Path.Gateway, previous.Path.Source))
        {
            try { return previous.Path with { Adapter = Network.WithCounters(previous.Path.Adapter, previous.Interface.GetIPStatistics()) }; }
            catch (NetworkInformationException) { } // The interface went away. Resolve the route again.
        }
        stale = false; // Cleared first, so a change during the read below forces another one.
        known = Network.Resolve(target);
        knownIndex = index;
        readAt = Stopwatch.GetTimestamp();
        return known?.Path;
    }
}

public record ProbeSample(DateTimeOffset At, double? Milliseconds, string Status);

/// <summary>Sampling error of each statistic, from resampling the phase it was measured in.</summary>
public record ProbeErrors(double P95, double P99, double Jitter);

public record ProbeStatistics(int Sent, int Received, double? Minimum, double? Median, double? Mean, double? Maximum,
    double? P95, double? P99, double? Jitter)
{
    /// <summary>Set for benchmark phases. The live view leaves it empty.</summary>
    public ProbeErrors? Errors { get; init; }
    public int Unanswered => Sent - Received;
    public double LossPercent => Sent == 0 ? 0 : 100.0 * Unanswered / Sent;

    public static ProbeStatistics From(IEnumerable<ProbeSample> samples)
    {
        var sequence = samples.ToArray();
        var values = sequence.Where(x => x.Milliseconds.HasValue).Select(x => x.Milliseconds!.Value).Order().ToArray();
        var differences = sequence.Zip(sequence.Skip(1), (a, b) => a.Milliseconds.HasValue && b.Milliseconds.HasValue
            ? Math.Abs(a.Milliseconds.Value - b.Milliseconds.Value) : (double?)null).OfType<double>().ToArray();
        if (values.Length == 0) return new(sequence.Length, 0, null, null, null, null, null, null, null);
        return new(sequence.Length, values.Length, values[0], Quantile(values, .5), values.Average(), values[^1],
            Quantile(values, .95), Quantile(values, .99), differences.Length == 0 ? null : differences.Average());
    }

    /// <summary>Adds sampling errors, so a comparison can tell a changed tail from an unlucky one.</summary>
    public static ProbeStatistics WithErrors(IEnumerable<ProbeSample> samples)
    {
        var sequence = samples.ToArray();
        var result = From(sequence);
        if (result.Received < 20) return result;
        // Queueing delay persists between probes, so neighbours are resampled together as blocks.
        const int block = 10, rounds = 400;
        var random = new Random(1); // Fixed seed: the same samples always give the same decision.
        var source = Array.ConvertAll(sequence, x => x.Milliseconds ?? double.NaN);
        var replies = new double[source.Length];
        var p95 = new double[rounds]; var p99 = new double[rounds]; var jitter = new double[rounds];
        for (int round = 0; round < rounds; round++)
        {
            int count = 0, steps = 0, from = 0;
            double previous = double.NaN, change = 0;
            for (int i = 0; i < source.Length; i++)
            {
                if (i % block == 0) { from = random.Next(source.Length); previous = double.NaN; }
                double value = source[(from + i % block) % source.Length];
                if (!double.IsNaN(value))
                {
                    replies[count++] = value;
                    if (!double.IsNaN(previous)) { change += Math.Abs(value - previous); steps++; }
                }
                previous = value;
            }
            var ordered = replies.AsSpan(0, count);
            ordered.Sort();
            p95[round] = count == 0 ? double.NaN : Quantile(ordered, .95);
            p99[round] = count == 0 ? double.NaN : Quantile(ordered, .99);
            jitter[round] = steps == 0 ? double.NaN : change / steps;
        }
        return result with { Errors = new(Deviation(p95), Deviation(p99), Deviation(jitter)) };
    }

    private static double Deviation(double[] draws)
    {
        var values = draws.Where(double.IsFinite).ToArray();
        if (values.Length < 2) return 0;
        double mean = values.Average();
        return Math.Sqrt(values.Sum(x => (x - mean) * (x - mean)) / (values.Length - 1));
    }

    public static double Quantile(ReadOnlySpan<double> ordered, double percentile)
    {
        double position = percentile * (ordered.Length - 1);
        int lo = (int)position;
        return ordered[lo] + (ordered[(int)Math.Ceiling(position)] - ordered[lo]) * (position - lo);
    }
}

public sealed class Probe : IDisposable
{
    private readonly Ping ping = new();
    private static readonly byte[] Payload = new byte[32];

    public async Task<ProbeSample> SendAsync(IPAddress target, CancellationToken cancellationToken)
    {
        var at = DateTimeOffset.UtcNow;
        long start = Stopwatch.GetTimestamp();
        try
        {
            var reply = await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(800), Payload, new PingOptions(), cancellationToken);
            return new(at, reply.Status == IPStatus.Success ? Stopwatch.GetElapsedTime(start).TotalMilliseconds : null, reply.Status.ToString());
        }
        catch (PingException) { return new(at, null, "ICMP unavailable (local API error)"); }
    }

    public void Dispose() => ping.Dispose();
}
