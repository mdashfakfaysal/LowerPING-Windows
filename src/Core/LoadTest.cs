namespace LowerPING;

public sealed record LoadEstimate(long PayloadBytes, double Mbps);

public sealed record LoadSchedule(LoadEstimate Estimate, long LimitBytes, int Probes, int IntervalMs,
    long BytesPerProbe, double CeilingMbps, long UnpacedMiB)
{
    internal const int MiB = 1 << 20, ReplyReserve = 4097, MinimumBlock = 32 * 1024;
    public bool Paced => Estimate.Mbps > CeilingMbps;

    // Even the last probe must have room for a request, including a worst-case POST reply.
    private static long RequiredBytes(int count, int intervalMs)
    {
        if (count is < 4 or > 500 || intervalMs is < 125 or > 2000)
            throw new ArgumentOutOfRangeException(nameof(count));
        int blocks = (intervalMs + 249) / 250;
        return MiB + 3 * ReplyReserve + (long)count * blocks * (MinimumBlock + ReplyReserve);
    }

    public static int MinimumMiB(int count, int intervalMs, int directions = 1)
    {
        if (directions is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(directions));
        long minimum = RequiredBytes(count, intervalMs) * directions;
        return Math.Max(16, (int)((minimum + MiB - 1) / MiB));
    }

    public static LoadSchedule Plan(LoadEstimate estimate, long limitBytes, int count, int intervalMs)
    {
        if (limitBytes < RequiredBytes(count, intervalMs))
            throw new InvalidOperationException($"Allow at least {MinimumMiB(count, intervalMs)} MiB for this phase including calibration.");
        if (!(estimate.Mbps > 0) || !double.IsFinite(estimate.Mbps) ||
            estimate.PayloadBytes is <= 0 or > MiB + 3 * ReplyReserve)
            throw new ArgumentOutOfRangeException(nameof(estimate));
        long perProbe = (limitBytes - estimate.PayloadBytes) / count;
        double ceiling = perProbe * 8.0 / (intervalMs * 1000.0 * 1.15);
        long unpaced = (long)Math.Ceiling((estimate.PayloadBytes +
            estimate.Mbps * 125 * count * intervalMs * 1.15) / MiB);
        return new(estimate, limitBytes, count, intervalMs, perProbe, ceiling, unpaced);
    }
}

public sealed record LoadProgress(string Direction, int ProbesStarted, long PayloadBytes, LoadSchedule? Schedule, bool Paced);
public sealed record LoadResult(string Direction, LoadSchedule? Schedule, long PayloadBytes, bool Paced,
    Phase? Measurement, double? ReferenceChangeMs, double? GatewayChangeMs, string Message, bool Actionable, bool RateLimited);

public sealed class LoadTest : IAsyncDisposable
{
    private readonly NetworkPath path;
    private readonly Phase idle;
    private readonly LoadPlan direction;
    private readonly int count, intervalMs;
    private readonly string name;
    private readonly LoadGenerator generator;
    private readonly IProgress<LoadProgress>? progress;
    private Task<LoadSchedule>? preparation;
    private int started;

    public static bool CanMeasure(Phase idle) => idle.Comparable && idle.Remote.Received >= 20 &&
        idle.Remote.LossPercent <= 5 && idle.DownloadMbps == 0 && idle.UploadMbps == 0;

    public LoadTest(NetworkPath path, Phase idle, LoadPlan direction, int count, int intervalMs,
        IProgress<LoadProgress>? progress = null)
        : this(path, idle, direction, count, intervalMs, progress, new LoadGenerator(direction, path)) { }

    internal LoadTest(NetworkPath path, Phase idle, LoadPlan direction, int count, int intervalMs,
        IProgress<LoadProgress>? progress, LoadGenerator generator)
    {
        this.path = path;
        this.idle = idle;
        this.direction = direction;
        this.count = count;
        this.intervalMs = intervalMs;
        this.progress = progress;
        this.generator = generator;
        name = direction.Upload is null ? "Download" : "Upload";
    }

    // One session owns one direction's budget. Both entry points reuse the same calibration.
    public Task<LoadSchedule> EstimateAsync(CancellationToken ct)
    {
        lock (generator) return preparation ??= PrepareAsync(ct);
    }

    private async Task<LoadSchedule> PrepareAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (direction.Download is not null && direction.Upload is not null)
            throw new ArgumentException("Measure one direction at a time.", nameof(direction));
        if (!CanMeasure(idle) || idle.Remote.Sent != count || idle.Target != path.Target ||
            idle.Adapter != path.Adapter.Id || idle.Gateway != path.Gateway || idle.Source != path.Source)
            throw new InvalidOperationException("Repeat the idle check on this path first.");
        await generator.PrepareAsync(count, intervalMs, progress, ct);
        return generator.Schedule!;
    }

    public async Task<LoadResult> RunAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("This load test has already run.");
        try
        {
            await EstimateAsync(ct).WaitAsync(ct);
            var phase = await Benchmark.MeasurePreparedAsync(name, path, count, intervalMs, direction, generator, ct);
            var message = Network.DiagnoseLoad(idle, phase, phase.Wireless, out bool actionable);
            return new(name, generator.Schedule, generator.PayloadBytes, generator.Paced, phase,
                Benchmark.Bufferbloat(idle, phase), Benchmark.Bufferbloat(idle, phase, true),
                generator.Problem ?? message, actionable && !generator.Paced, generator.RateLimited);
        }
        catch (InvalidOperationException ex)
        {
            return new(name, generator.Schedule, generator.PayloadBytes, generator.Paced,
                null, null, null, ex.Message, false, generator.RateLimited);
        }
    }

    public ValueTask DisposeAsync() => generator.DisposeAsync();
}
