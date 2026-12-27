using System.Net;
using LowerPING;

internal static class MonitorBench
{
    public static async Task Run()
    {
        const int warmup = 20, block = 100, blocks = 3;
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        int count = 0;
        TimeSpan start = default;
        var timings = new List<double>();
        await LiveMonitor.RunAsync(IPAddress.Parse("1.1.1.1"), Profile.ExtremeCompetitivePerformance,
            Environment.ProcessPath, reading =>
            {
                if (reading.Interval != 180 || reading.Path is null || reading.Gateway is null)
                    throw new InvalidOperationException("Expected in-game cadence on a routed link with a gateway.");
                count++;
                if (count == warmup) start = Environment.CpuUsage.TotalTime;
                if (count <= warmup || (count - warmup) % block != 0) return;
                var now = Environment.CpuUsage.TotalTime;
                timings.Add((now - start).TotalMilliseconds / block);
                start = now;
                if (timings.Count == blocks) stop.Cancel();
            }, stop.Token);
        if (timings.Count != blocks) throw new TimeoutException("Monitor measurement incomplete.");
        Console.WriteLine($"LiveMonitor (180 ms), CPU ms/sample, {blocks} × {block} after {warmup} warm-up: " +
            string.Join(", ", timings.Select(t => t.ToString("F3"))) + $", mean {timings.Average():F3}");
    }
}
