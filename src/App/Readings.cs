using System.Net;

namespace LowerPING.App;

internal record Reading(DateTimeOffset At, ProbeSample? Router, ProbeSample? Server, string? Route, bool Wireless=false)
{
    public double? Local => Router?.Milliseconds;
    public double? Remote => Server?.Milliseconds;
    public static string Ms(double? value) => value is double v ? $"{v:0.0} ms" : "No reply";
    public string RouterText => Router is null ? "No gateway" : Ms(Local);
    public string Description => $"{At:HH:mm:ss} · Router {RouterText} · Public server {Ms(Remote)}";
}

// One worker per target. Even the synchronous part of path discovery runs off the dispatcher.
internal static class Sampling
{
    public static async Task MonitorAsync(IPAddress target, Action<Reading> emit, CancellationToken ct, int intervalMs=1000)
    {
        var paths = new PathReader(target);
        using var router = new Probe();
        using var server = new Probe();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Clamp(intervalMs,250,5000)));
        do
        {
            var now = DateTimeOffset.Now;
            Reading reading;
            try
            {
                var path = paths.Read();
                if (path is null) reading = new(now, null, null, null);
                else
                {
                    var remote = Send(server, target);
                    var local = IPAddress.TryParse(path.Gateway, out var gateway)
                        ? await Send(router, gateway) : null;
                    reading = new(now, local, await remote,
                        $"{path.Adapter.Id}/{path.Source}/{path.Gateway}/{target}",path.Adapter.Type=="Wireless80211");
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                paths.Invalidate();
                reading = new(now, null, null, null);
            }
            emit(reading);
        } while (await timer.WaitForNextTickAsync(ct));

        async Task<ProbeSample> Send(Probe probe, IPAddress address)
        {
            try { return await probe.SendAsync(address, ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { return new(DateTimeOffset.UtcNow, null, "Probe unavailable"); }
        }
    }
}

internal sealed class History
{
    private readonly List<Reading> rows = [];
    public Reading? Last => rows.LastOrDefault();
    public double Peak { get; private set; }

    public void Clear()
    {
        rows.Clear();
        Peak = 0;
    }

    public void Add(Reading reading)
    {
        if (Last is { } last && (last.Route != reading.Route || reading.At <= last.At ||
            reading.At - last.At > TimeSpan.FromMinutes(15))) Clear();
        rows.Add(reading);
        while (rows[0].At < reading.At.AddMinutes(-15) || rows.Count > 3601) rows.RemoveAt(0);
        Peak = Math.Max(Peak, Math.Max(reading.Remote ?? 0, reading.Local ?? 0));
    }

    public Reading[] Window(int minutes) => Last is { } last
        ? rows.Where(r => r.At >= last.At.AddMinutes(-minutes)).ToArray() : [];

    public (string Title, string Detail) Cause(Trace trace)
    {
        if (Last is null) return ("No readings yet", "Start measuring to compare the router and public server.");
        if (Last.Route is null) return ("No usable route", "Check your connection. LowerPING is retrying.");
        if (Last.Remote is null) return ("No server reply", "Ping may be blocked. Try another public address in Settings.");
        if (Last.Router is null) return ("No routed gateway", "Only the server replied. Check your connection to the router.");
        var router = trace.Router;
        var server = trace.Server;
        if (server.Sent < 20) return ("Still measuring", "Leave measurement running to compare replies.");
        if (router.Received == 0) return ("No router replies", "Routers can ignore ping. Check the gateway on this connection.");
        var verdict = Network.Diagnose(router, server, Last.Wireless).Split(" · ", 2);
        if (verdict[0].StartsWith("No problem") && trace.Spikes.Count>0)
            return ("Public server ping spiked", $"Peak {Reading.Ms(server.Maximum)}. Router p95 was {Reading.Ms(router.P95)}. Ping alone can’t identify the cause.");
        string details = verdict[1].Split(" Try Quick test")[0].Replace("reference", "server");
        return (verdict[0], char.ToUpper(details[0]) + details[1..]);
    }
}

internal record Spike(int Start, int End, int Peak);
internal sealed class Trace(Reading[] rows, int minutes)
{
    public Reading[] Rows { get; } = rows;
    public int Minutes { get; } = minutes;
    public ProbeStatistics Server { get; } = Stats(rows);
    public ProbeStatistics Router { get; } = ProbeStatistics.From(rows.Select(x => x.Router).OfType<ProbeSample>());
    private List<Spike>? spikes;
    public List<Spike> Spikes => spikes ??= FindSpikes(Rows, Server);
    private static ProbeStatistics Stats(Reading[] samples) => ProbeStatistics.From(samples.Select(x => x.Server).OfType<ProbeSample>());

    // Highlight excursions only after a baseline. Missing replies are gaps, never zero or spikes.
    private static List<Spike> FindSpikes(Reading[] samples, ProbeStatistics stats)
    {
        List<Spike> result = [];
        if (stats.Received < 20) return result;
        for (int i = 0; i < samples.Length; i++)
        {
            if (!(samples[i].Remote > stats.Median + 20)) continue;
            if (result.Count != 0 && samples[i].At - samples[result[^1].End].At <= TimeSpan.FromSeconds(5))
            {
                var s = result[^1];
                result[^1] = s with { End = i, Peak = samples[i].Remote > samples[s.Peak].Remote ? i : s.Peak };
            }
            else result.Add(new(i, i, i));
        }
        return result;
    }
}
