using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace LowerPING;

internal record LiveReading(NetworkPath? Path, ProbeSample? Gateway, ProbeSample? Remote, double Down, double Up, string? Game,
    double AppCpu, long AppMemory, int Interval);

internal static class LiveMonitor
{
    public static async Task RunAsync(IPAddress target, Profile profile, string? executable, Action<LiveReading> emit, CancellationToken ct)
    {
        using var signal = new SemaphoreSlim(0, 1);
        var paths = new PathReader(target);
        var gate = new object();
        bool ending = false;
        NetworkAddressChangedEventHandler changed = (_, _) =>
        {
            paths.Invalidate();
            lock (gate) { if (!ending && signal.CurrentCount == 0) signal.Release(); }
        };
        NetworkChange.NetworkAddressChanged += changed;
        NetworkAvailabilityChangedEventHandler availability = (_, _) => changed(null, EventArgs.Empty);
        NetworkChange.NetworkAvailabilityChanged += availability;
        using var local = new Probe();
        using var remote = new Probe();
        Adapter? previous = null;
        long last = Stopwatch.GetTimestamp();
        long gameCheck = 0;
        var cpuTime = Environment.CpuUsage.TotalTime;
        string? game = null;
        int alertBurst = 0;
        var recent = new Queue<double>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                long now = Stopwatch.GetTimestamp();
                if (gameCheck == 0 || Stopwatch.GetElapsedTime(gameCheck, now).TotalSeconds >= 2)
                {
                    game = Protection.RunningGame(executable);
                    gameCheck = now;
                }
                double seconds = Math.Max(.001, Stopwatch.GetElapsedTime(last, now).TotalSeconds);
                var path = paths.Read();
                var active = path?.Adapter;
                double down = Throughput(active?.Received, previous?.Received), up = Throughput(active?.Sent, previous?.Sent);
                if (active?.Id != previous?.Id) { down = up = 0; recent.Clear(); }
                double Throughput(long? a, long? b) => a >= b && b >= 0 ? 8 * (a!.Value - b!.Value) / seconds / 1_000_000 : 0;
                // Process.Refresh would snapshot every process on the system to read this one.
                var cpuNow = Environment.CpuUsage.TotalTime;
                double cpu = 100 * (cpuNow - cpuTime).TotalSeconds / seconds / Environment.ProcessorCount;
                cpuTime = cpuNow;

                ProbeSample? gatewayPing = null, remotePing = null;
                if (path is not null)
                {
                    var internet = remote.SendAsync(target, ct);
                    if (IPAddress.TryParse(path.Gateway, out var gateway)) gatewayPing = await local.SendAsync(gateway, ct);
                    remotePing = await internet;
                    if (remotePing.Milliseconds is not double elapsed) alertBurst = 8;
                    else
                    {
                        if (recent.Count >= 8 && elapsed > recent.Average() + 12) alertBurst = 8;
                        recent.Enqueue(elapsed);
                        if (recent.Count > 24) recent.Dequeue();
                    }
                }

                bool extreme = profile is Profile.ExtremeCompetitivePerformance or Profile.Custom;
                bool activeLoad = Math.Max(down, up) >= 5 || alertBurst > 0;
                int interval = active is null ? 1800 : extreme && game is not null ? 180 : extreme && activeLoad ? 250 :
                    game is not null ? 450 : activeLoad ? 650 : extreme ? 850 : 1400;
                alertBurst = Math.Max(0, alertBurst - 1);
                emit(new(path, gatewayPing, remotePing, down, up, game, Math.Max(0, cpu), Environment.WorkingSet, interval));
                previous = active;
                last = now;
                await signal.WaitAsync(TimeSpan.FromMilliseconds(interval), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            lock (gate) ending = true;
            NetworkChange.NetworkAddressChanged -= changed;
            NetworkChange.NetworkAvailabilityChanged -= availability;
        }
    }
}
