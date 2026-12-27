using System.Diagnostics;
using System.Globalization;
using System.Net;

namespace LowerPING;

public record LoadPlan(Uri? Download, Uri? Upload, int BudgetMiB)
{
    public bool Enabled => Download is not null || Upload is not null;

    public IEnumerable<(string Name, LoadPlan Plan)> Directions()
    {
        Validate();
        if (Download is not null) yield return ("Download", this with { Upload = null });
        if (Upload is not null) yield return ("Upload", this with { Download = null });
    }

    public void Validate()
    {
        if (!Enabled || BudgetMiB is < 16 or > 8192) throw new ArgumentException("Enter a load endpoint and a per-phase budget from 16 to 8192 MiB.");
        foreach (var uri in new[] { Download, Upload }.OfType<Uri>())
            if (!uri.IsAbsoluteUri || uri.Scheme != "https" || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 || uri.AbsoluteUri.Length > 2048)
                throw new ArgumentException("Use an HTTPS load endpoint without credentials or a fragment.");
    }
}

public record FramePlan(string File, int Pid);
public record Frames(int Count, string SwapChain, double Median, double P95, double P99);
public record MachineMetrics(double? CpuP95, double? DpcP95, double? InterruptsP95, int Intervals, Frames? Frames);
public record Phase(string Name, DateTimeOffset Start, double Seconds, string Target, string? Gateway, Guid Adapter, long LinkBits,
    ProbeStatistics Remote, ProbeStatistics Local, MachineMetrics Machine, double ReceivedMbps, double SentMbps,
    double DownloadMbps, double UploadMbps, long Errors, long Discards, bool Comparable, string[] Notes)
{
    public bool Wireless { get; init; }
    internal string? Source { get; init; }
    internal WifiWindow? Wifi { get; init; }
}
public record TrialRun(Phase Idle, Phase? Loaded);

public static class Benchmark
{
    public static double? Bufferbloat(Phase idle, Phase loaded, bool gateway = false)
    {
        var a = gateway ? idle.Local : idle.Remote;
        var b = gateway ? loaded.Local : loaded.Remote;
        if (!TrialLink.Comparable(idle, loaded) || (gateway && idle.Gateway is null) ||
            idle.DownloadMbps != 0 || idle.UploadMbps != 0 || (loaded.DownloadMbps > 0) == (loaded.UploadMbps > 0) ||
            a.Sent != b.Sent || a.Received < 20 || b.Received < 20 || a.LossPercent > 5 || b.LossPercent > 5) return null;
        return b.P95 - a.P95;
    }

    public static async Task<TrialRun> RunAsync(string name, NetworkPath path, Profile profile, LoadPlan? load, FramePlan? frames,
        Action<string> progress, CancellationToken ct, TrialLink? link = null)
    {
        link ??= new(path);
        bool extreme = profile is Profile.ExtremeCompetitivePerformance or Profile.Custom;
        int count = extreme ? 160 : 120;
        int interval = extreme ? 200 : 300;
        progress($"{name} · idle");
        var idle = await MeasureAsync(name + " idle", path, count, interval, null, frames, ct, link);
        if (load?.Enabled != true) return new(idle, null);
        progress($"{name} · controlled load");
        return new(idle, await MeasureAsync(name + " loaded", path, count, interval, load, frames, ct, link));
    }

    public static async Task<Phase> MeasureAsync(string name, NetworkPath path, int count, int interval, LoadPlan? load,
        FramePlan? frames, CancellationToken ct, TrialLink? link = null)
    {
        if (count is < 4 or > 500 || interval is < 125 or > 2000) throw new ArgumentOutOfRangeException(nameof(count));
        if (load is not null) load.Validate();
        await using var generator = load is null ? null : new LoadGenerator(load, path);
        if (generator is not null)
        {
            // Retention trials pass their shared TrialLink and must never substitute paced traffic.
            if (link is null && frames is null) await generator.PrepareAsync(count, interval, null, ct);
        }
        return await MeasurePreparedAsync(name, path, count, interval, load, generator, ct, frames, link);
    }

    internal static async Task<Phase> MeasurePreparedAsync(string name, NetworkPath path, int count, int interval,
        LoadPlan? load, LoadGenerator? generator, CancellationToken ct, FramePlan? frames = null, TrialLink? link = null)
    {
        IPAddress target = IPAddress.Parse(path.Target);
        IPAddress? gateway = path.Gateway is null ? null : IPAddress.Parse(path.Gateway);
        ct.ThrowIfCancellationRequested();
        link ??= new(path);
        using var watch = link.Wireless ? WlanWatch.TryStart(path.Adapter.Id) : null;
        var adaptive = generator?.Adaptive == true ? generator : null;
        if (generator is not null && adaptive is null) await generator.WarmUpAsync(count * interval / 1000.0, ct);
        await using var scope = new AccountingScope(link, target, gateway);
        var start = DateTimeOffset.UtcNow;
        long started = Stopwatch.GetTimestamp();
        if (adaptive is null) generator?.BeginMeasurement();
        else adaptive.StartAdaptive(gateway is not null, ct);
        var remote = CollectAsync(target, count, interval, started, ct, adaptive, false);
        var local = gateway is null ? Task.FromResult(Array.Empty<ProbeSample>()) : CollectAsync(gateway, count, interval, started, ct, adaptive, true);
        await Task.WhenAll(remote, local);
        long ended = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(started, ended).TotalSeconds;
        if (generator is not null) await generator.StopAsync();
        ct.ThrowIfCancellationRequested();
        var trace = await scope.FinishAsync();
        var notes = new List<string>(trace.Notes);
        if (link.Wireless && watch?.Changes != 0)
            notes.Add(watch is null ? "Wi-Fi change notifications unavailable." : "Wi-Fi roamed or disconnected during the phase.");
        bool comparable = notes.Count == 0;
        if (adaptive is not null) notes.Add(adaptive.Description);
        if (generator is not null && generator.Problem is { } problem) { notes.Add(problem); comparable = false; }
        if (load?.Download is not null && generator?.DownloadBytes == 0 || load?.Upload is not null && generator?.UploadBytes == 0)
        {
            notes.Add("At least one configured transfer direction delivered no payload.");
            comparable = false;
        }
        var frameSummary = frames is null ? null : await FrameCapture.ReadAsync(frames, started, ended, ct);
        if (frames is not null && frameSummary is null) notes.Add("Representative frame timing was unavailable or incomplete.");
        return new(name, start, seconds, path.Target, path.Gateway, path.Adapter.Id, path.Adapter.LinkBits,
            ProbeStatistics.WithErrors(await remote), ProbeStatistics.WithErrors(await local), trace.Machine with { Frames = frameSummary },
            Mbps(trace.Received, seconds), Mbps(trace.Sent, seconds), Mbps(generator?.DownloadBytes ?? 0, seconds),
            Mbps(generator?.UploadBytes ?? 0, seconds), trace.Errors, trace.Discards, comparable, notes.ToArray())
            { Wireless = link.Wireless, Wifi = link.Window, Source = path.Source };
    }

    private static double Mbps(long bytes, double seconds) => bytes < 0 ? -1 : 8.0 * bytes / seconds / 1_000_000;

    private static async Task<ProbeSample[]> CollectAsync(IPAddress target, int count, int interval, long start,
        CancellationToken ct, LoadGenerator? adaptive, bool gateway)
    {
        using var probe = new Probe();
        var samples = new ProbeSample[count];
        for (int i = 0; i < count; i++)
        {
            var remaining = TimeSpan.FromMilliseconds(interval * i) - Stopwatch.GetElapsedTime(start);
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct);
            else if (i > 0) start = Stopwatch.GetTimestamp() - (long)(interval * i / 1000.0 * Stopwatch.Frequency);
            adaptive?.Advance(gateway, i + 1);
            samples[i] = await probe.SendAsync(target, ct);
        }
        return samples;
    }

    private sealed class AccountingScope : IAsyncDisposable
    {
        private readonly CancellationTokenSource end = new();
        private readonly Task sampler;
        private readonly TrialLink link;
        private readonly IPAddress target;
        private readonly IPAddress? gateway;
        private readonly List<(double? Cpu, double? Dpc, double? Interrupts)> host = [];
        private readonly HashSet<string> notes = [];
        private readonly Adapter? first;
        private readonly PerformanceCounters performance = new();

        public AccountingScope(TrialLink link, IPAddress target, IPAddress? gateway)
        {
            this.link = link;
            this.target = target;
            this.gateway = gateway;
            first = SampleAdapter();
            sampler = LoopAsync();
        }

        private Adapter? SampleAdapter()
        {
            var current = Network.Path(target);
            if (!link.Observe(current) || (gateway is not null && Network.BestInterface(gateway) != Network.BestInterface(target)))
                notes.Add(link.Wireless ? "Route or Wi-Fi association or rates changed beyond bounds, or Wi-Fi details were unavailable."
                    : "Route, gateway or link speed changed during the phase.");
            return current?.Adapter;
        }

        private async Task LoopAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try
            {
                while (await timer.WaitForNextTickAsync(end.Token)) { SampleAdapter(); host.Add(performance.Sample()); }
            }
            catch (OperationCanceledException) when (end.IsCancellationRequested) { }
        }

        public async Task<(long Received, long Sent, long Errors, long Discards, MachineMetrics Machine, string[] Notes)> FinishAsync()
        {
            end.Cancel();
            await sampler;
            var last = SampleAdapter();
            static long Delta(long? a, long? b) => a >= 0 && b >= a ? b!.Value - a!.Value : -1;
            long received = Delta(first?.Received, last?.Received), sent = Delta(first?.Sent, last?.Sent);
            long errors = Delta(first?.Errors, last?.Errors), discards = Delta(first?.Discards, last?.Discards);
            if (new[] { received, sent, errors, discards }.Any(v => v < 0)) notes.Add("Adapter counters reset or were unavailable.");
            double? Metric(Func<(double? Cpu, double? Dpc, double? Interrupts), double?> select)
            {
                var data = host.Select(select).OfType<double>().Order().ToArray();
                return data.Length < 5 ? null : ProbeStatistics.Quantile(data, .95);
            }
            return (received, sent, errors, discards, new(Metric(x => x.Cpu), Metric(x => x.Dpc), Metric(x => x.Interrupts), host.Count, null), notes.ToArray());
        }

        public async ValueTask DisposeAsync()
        {
            end.Cancel();
            try { await sampler; }
            finally { performance.Dispose(); end.Dispose(); }
        }
    }
}

public static class FrameCapture
{
    public static async Task<Frames?> ReadAsync(FramePlan plan, long start, long end, CancellationToken ct)
    {
        if (plan.Pid < 1 || !LocalPath.IsSafeFile(plan.File, ".csv", 128 * 1024 * 1024)) return null;
        try
        {
            using var input = new FileStream(plan.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(input);
            var header = (await reader.ReadLineAsync(ct))?.Split(',');
            if (header is null) return null;
            int pidIndex = Array.IndexOf(header, "ProcessID"), clockIndex = Array.IndexOf(header, "QPCTime"),
                swapIndex = Array.IndexOf(header, "SwapChainAddress"), frameIndex = Array.IndexOf(header, "MsBetweenPresents");
            if (clockIndex < 0) clockIndex = Array.IndexOf(header, "CPUStartQPC");
            if (new[] { pidIndex, clockIndex, swapIndex }.Any(i => i < 0)) return null;
            var bySwap = new Dictionary<string, List<(long Tick, double Ms)>>(StringComparer.Ordinal);
            long maxBytes = input.Length;
            int lines = 0;
            while (lines++ < 500_000 && input.Position <= maxBytes + 65536 && await reader.ReadLineAsync(ct) is { } line)
            {
                if (line.Length > 4096) return null;
                var fields = line.Split(',');
                if (fields.Length != header.Length || !int.TryParse(fields[pidIndex], out int pid) || pid != plan.Pid ||
                    !long.TryParse(fields[clockIndex], out long tick) || tick < start || tick > end) continue;
                if (!bySwap.TryGetValue(fields[swapIndex], out var list)) bySwap[fields[swapIndex]] = list = [];
                if (list.Count > 0 && list[^1].Tick >= tick) continue;
                double ms = 0;
                if (frameIndex >= 0) double.TryParse(fields[frameIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out ms);
                else if (list.Count > 0) ms = Stopwatch.GetElapsedTime(list[^1].Tick, tick).TotalMilliseconds;
                list.Add((tick, double.IsFinite(ms) && ms is > 0 and <= 5000 ? ms : 0));
            }
            if (bySwap.Count == 0) return null;
            var best = bySwap.MaxBy(x => x.Value.Count);
            if (best.Value.Count < 300 || best.Value[^1].Tick - best.Value[0].Tick < (end - start) * .8) return null;
            var sorted = best.Value.Select(x => x.Ms).Where(ms => ms > 0).Order().ToArray();
            if (sorted.Length < 300 || sorted.Length < best.Value.Count * .98) return null;
            return new(sorted.Length, best.Key, ProbeStatistics.Quantile(sorted, .5), ProbeStatistics.Quantile(sorted, .95), ProbeStatistics.Quantile(sorted, .99));
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}

public static class LocalPath
{
    public static bool IsSafeFile(string file, string extension, long maximumBytes)
    {
        if (file.Length < 4 || file.Length > 260 || !char.IsAsciiLetter(file[0]) || file[1] != ':' || file[2] != '\\' || file[2..].Contains(':') ||
            !string.Equals(Path.GetExtension(file), extension, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var info = new FileInfo(file);
            return string.Equals(info.FullName, file, StringComparison.OrdinalIgnoreCase) && info.Exists && info.Length <= maximumBytes && NoReparsePoints(info);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (ArgumentException) { return false; }
    }

    public static bool NoReparsePoints(FileSystemInfo entry)
    {
        for (FileSystemInfo? part = entry; part is not null; part = part is FileInfo file ? file.Directory : ((DirectoryInfo)part).Parent)
            if ((part.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }
}
