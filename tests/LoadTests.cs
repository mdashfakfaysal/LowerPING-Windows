using System.Net;
using LowerPING;

internal static class LoadTests
{
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    public static async Task Run()
    {
        var plan = new LoadPlan(new("https://example.invalid/down"), new("https://example.invalid/up"), 256);
        var directions = plan.Directions().ToArray();
        // Reproduce the original 6 x 250 ms check. A 173.5 Mbps payload stream
        // consumes 32 MiB in less than the fixed 1.5 s warm-up alone.
        var shared = plan with { BudgetMiB = 32 };
        await using (var legacy = new LoadGenerator(shared, new SimulatedLink()))
        {
            try
            {
                await legacy.WarmUpAsync(1.5, CancellationToken.None);
                throw new InvalidOperationException("Expected the old warm-up to exhaust the shared cap.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("32 MiB")) { }
        }
        try
        {
            LoadGenerator.CheckBudget(32, 32L << 20, 173.5e6 / 8, 1.5);
            throw new InvalidOperationException("Expected the recorded 68 MiB estimate.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("68 MiB"))
        {
            Console.WriteLine("      Reproduced legacy warm-up exhaustion and 68 MiB estimate at 173.5 Mbps.");
        }
        await AdaptiveChecks();
        Check(directions.Length == 2 && directions[0].Plan == (plan with { Upload = null }) &&
            directions[1].Plan == (plan with { Download = null }), "Each direction needs an isolated phase.");

        LoadGenerator.CheckBudget(256, 5_000_000, 5_000_000, 30);
        try
        {
            LoadGenerator.CheckBudget(256, 25_000_000, 12_500_000, 30);
            throw new InvalidOperationException("100 Mbps cannot fit the full test in 256 MiB.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("436 MiB") && ex.Message.Contains("256 MiB")) { }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var slow = new SlowUpload();
        await using (var generator = new LoadGenerator(directions[1].Plan, slow))
        {
            var warm = generator.WarmUpAsync(30, timeout.Token);
            await slow.BothWriting.Task.WaitAsync(timeout.Token);
            Check(generator.UploadBytes == 2 * 8192, "Incomplete uploads should count each completed stream write.");
            Check(!warm.IsCompleted, "A partial POST is not a completed warm-up.");
            try
            {
                generator.BeginMeasurement();
                throw new InvalidOperationException("Premature measurement was allowed.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("warm-up")) { }
            slow.Release.SetResult();
            await warm;
            Check(generator.UploadBytes == 2 * 65536, "The first requests should fit slow links.");
            generator.BeginMeasurement();
            Check(generator.UploadBytes == 0, "Exclude all warm-up bytes from the measured rate.");
        }

        await using (var generator = new LoadGenerator(directions[1].Plan with { BudgetMiB = 16 }, new FastUpload()))
        {
            try
            {
                await generator.WarmUpAsync(30, timeout.Token);
                throw new InvalidOperationException("The cap must hold even during warm-up.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("16 MiB")) { }
            Check(generator.UploadBytes is > 0 and <= 16 * 1024 * 1024, "Parallel writers exceeded their shared budget.");
        }

        await using (var generator = new LoadGenerator(directions[1].Plan, new LargeResponse()))
        {
            try
            {
                await generator.WarmUpAsync(30, timeout.Token);
                throw new InvalidOperationException("Mixed upload and large response accepted.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("4 KiB")) { }
        }
        var progress = new LoadGenerator.TransferProgress();
        long second = System.Diagnostics.Stopwatch.Frequency;
        progress.Reset(0);
        progress.Mark(second);
        Check(progress.Stalled(0, 9 * second), "A burst followed by a stall passed the quick test.");
        progress.Mark(13 * second);
        Check(progress.Stalled(0, 19 * second), "A mid-transfer stall was missed.");
        progress.Reset(0);
        for (int i = 1; i < 10; i++) progress.Mark(i * second);
        Check(!progress.Stalled(0, 10 * second), "Slow sustained traffic rejected.");

        var stats = new ProbeStatistics(40, 40, 1, 2, 3, 10, 8, 10, 1);
        var idle = new Phase("Idle", DateTimeOffset.UnixEpoch, 10, "192.0.2.2", "192.0.2.1", Guid.NewGuid(),
            100000000, stats, stats, new(null, null, null, 0, null), 0, 0, 0, 0, 0, 0, true, []);
        var download = idle with { Remote = stats with { P95 = 18 }, DownloadMbps = 80 };
        await SessionChecks(idle, directions[0].Plan);
        var upload = idle with { Remote = stats with { P95 = 45 }, UploadMbps = .9 };
        Check(Benchmark.Bufferbloat(idle, download) == 10 && Benchmark.Bufferbloat(idle, upload) == 37 &&
            Benchmark.Bufferbloat(idle, upload, gateway: true) == 0, "Mixing endpoints or load directions.");
        Check(Benchmark.Bufferbloat(idle, upload with { DownloadMbps = 1 }) is null &&
            Benchmark.Bufferbloat(idle, download with { Comparable = false }) is null &&
            Benchmark.Bufferbloat(idle, upload with { Target = "192.0.2.3" }) is null &&
            Benchmark.Bufferbloat(idle, upload with { Remote = stats with { Received = 1 } }) is null,
            "Mixed, incomparable, unmatched or sparsely answered phases should not produce a delta.");
    }

    private sealed class Updates : IProgress<LoadProgress>
    {
        public List<LoadProgress> Values { get; } = [];
        public void Report(LoadProgress value) => Values.Add(value);
    }

    private static async Task SessionChecks(Phase idle, LoadPlan plan)
    {
        var path = new NetworkPath(idle.Target, new(idle.Adapter, 1, 1, "Test", "", "Ethernet", "Up",
            idle.LinkBits, 1500, 1500, "", "", "", 0, 0, 0, 0), idle.Gateway);
        var updates = new Updates();
        var handler = new SimulatedLink();
        await using (var test = new LoadTest(path, idle, plan, 40, 250, updates, new LoadGenerator(plan, handler)))
        {
            var preview = await test.EstimateAsync(default);
            Check(await test.EstimateAsync(default) == preview && updates.Values.Count == 2 &&
                updates.Values[0].PayloadBytes == 0 && updates.Values[1].PayloadBytes == preview.Estimate.PayloadBytes &&
                updates.Values[1].Schedule == preview, "Preview must report and reuse one bounded calibration.");
        }
        var rejected = new MeteredLink(10) { Reject = true };
        await using (var test = new LoadTest(path, idle with { Comparable = false }, plan, 40, 250, updates, new LoadGenerator(plan, rejected)))
        {
            var result = await test.RunAsync(default);
            Check(result.Measurement is null && !result.Actionable && rejected.Requests == 0, "Started with unreliable idle data.");
        }
        await using (var test = new LoadTest(path, idle, plan, 40, 250, updates, new LoadGenerator(plan, rejected)))
        {
            var result = await test.RunAsync(default);
            Check(result.RateLimited && !result.Actionable && result.Message.Contains("429") && result.ReferenceChangeMs is null &&
                rejected.Requests == 1, "Provider refusal lost in public result.");
        }
    }

    private static async Task AdaptiveChecks()
    {
        var both = new LoadPlan(new("https://speed.cloudflare.com/__down?bytes=25000000"), new("https://speed.cloudflare.com/__up"), 32);
        var down = both with { Upload = null };
        var up = both with { Download = null };
        foreach (int speed in new[] { 1, 10, 100, 500, 1000 })
        {
            Console.Write($"      {speed,4} Mbps simulated, MiB per direction incl. calibration");
            foreach (var (limit, count, interval) in new[] { (32, 40, 250), (256, 40, 250), (256, 150, 200) })
            {
                long download = await Simulate(down with { BudgetMiB = limit }, speed, count, interval);
                long upload = await Simulate(up with { BudgetMiB = limit }, speed, count, interval);
                Console.Write($" | {count} probes/{limit}: {download / 1048576.0:F2} down {upload / 1048576.0:F2} up");
            }
            Console.WriteLine();
        }

        long fast = await Simulate(down, 500, 40, 250);
        long slow = await Simulate(up, 1, 40, 250);
        Check(fast > 10 * slow, "The slower direction inherited the fast link estimate.");
        await Simulate(down, 1, 40, 250, 1000);
        await Simulate(up, 1000, 40, 250, 1);
        await Simulate(up with { BudgetMiB = 16 }, 100, 150, 200, reply: 4096);

        // Exercise the concurrent production pump, including the original shared 32 MiB case.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using (var generator = new LoadGenerator(both, new SimulatedLink()))
        {
            await generator.PrepareAsync(6, 250, null, deadline.Token);
            Check(generator.PayloadBytes <= 2L << 20, "Shared warm-up ran away.");
            generator.StartAdaptive(true, deadline.Token);
            for (int i = 1; i <= 6; i++)
            {
                generator.Advance(true, i);
                generator.Advance(false, i);
                await Task.Delay(250, deadline.Token);
            }
            await generator.StopAsync();
            Check(generator.Problem is null && generator.PayloadBytes <= 32L << 20 &&
                generator.DownloadBytes > 0 && generator.UploadBytes > 0 && generator.Paced,
                generator.Problem ?? "The short shared check failed to produce both rates.");
        }

        var rejected = new MeteredLink(100) { Reject = true };
        await using (var generator = new LoadGenerator(down, rejected))
        {
            try
            {
                await generator.PrepareAsync(500, 2000, null, deadline.Token);
                throw new InvalidOperationException("Insufficient allowance accepted.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains($"{LoadSchedule.MinimumMiB(500, 2000)} MiB")) { }
            Check(rejected.Requests == 0, "Too little data should be detected before calibration.");
            try
            {
                await generator.PrepareAsync(40, 250, null, deadline.Token);
                throw new InvalidOperationException("429 accepted.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("429")) { }
            Check(rejected.Requests == 1 && generator.PayloadBytes == 0, "Retried a rate-limited endpoint.");
        }

        var stalled = new MeteredLink(10) { Stall = true };
        await using (var generator = new LoadGenerator(down, stalled))
        {
            using var cancel = new CancellationTokenSource();
            var pending = generator.PrepareAsync(40, 250, null, cancel.Token);
            cancel.Cancel();
            try { await pending; throw new InvalidOperationException("Cancellation ignored."); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            Check(stalled.Requests == 1, "Cancellation started more requests.");
        }
        var interrupted = new MeteredLink(100);
        await using (var generator = new LoadGenerator(down, interrupted))
        {
            await generator.PrepareAsync(40, 250, null, deadline.Token, interrupted.Clock);
            generator.StartAdaptive(false, deadline.Token);
            generator.Advance(false, 1);
            while (generator.DownloadBytes == 0) await Task.Delay(10, deadline.Token);
            interrupted.Reject = true;
            generator.Advance(false, 2);
            while (generator.Problem is null) await Task.Delay(10, deadline.Token);
            await generator.StopAsync();
            Check(generator.RateLimited && generator.Problem.Contains("429") && generator.DownloadBytes > 0 &&
                generator.PayloadBytes == interrupted.Bytes, "Lost the reason or partial payload after a mid-phase refusal.");
        }
        await using (var generator = new LoadGenerator(up, new MeteredLink(1) { Stall = true }))
        {
            try
            {
                await generator.PrepareAsync(40, 250, null, deadline.Token);
                throw new InvalidOperationException("Stalled calibration accepted.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("stalled")) { }
        }
    }

    private static async Task<long> Simulate(LoadPlan plan, double speed, int count, int interval,
        double? changed = null, int reply = 0)
    {
        var handler = new MeteredLink(speed) { Reply = reply };
        await using var generator = new LoadGenerator(plan, handler);
        await generator.PrepareAsync(count, interval, null, default, handler.Clock);
        var schedule = generator.Schedule!;
        Check(Math.Abs(schedule.Estimate.Mbps - speed) < .1 && schedule.Estimate.PayloadBytes == handler.Bytes &&
            handler.Bytes <= (1 << 20) + 3 * reply, "Calibration rate or cost incorrect.");
        generator.BeginMeasurement();
        var clock = handler.Clock;
        long start = clock.GetTimestamp();
        double elapsed = 0;
        int lastProbe = 0;
        while (elapsed < count * interval)
        {
            int probe = 1 + (int)(elapsed / interval);
            if (changed.HasValue && probe > count / 2) handler.Speed = changed.Value;
            long before = generator.PayloadBytes;
            TimeSpan delay = await generator.StepAsync(0, probe, default);
            if (generator.PayloadBytes > before) lastProbe = probe;
            Check(generator.PayloadBytes == handler.Bytes && handler.Bytes <= schedule.LimitBytes &&
                handler.Bytes <= schedule.Estimate.PayloadBytes + probe * schedule.BytesPerProbe,
                "Transferred future probes' bytes or miscounted a response.");
            clock.Advance(delay);
            elapsed = clock.GetElapsedTime(start).TotalMilliseconds;
        }
        Check(lastProbe >= count - 2 && (plan.Upload is null ? generator.DownloadBytes : generator.UploadBytes) > 0,
            $"No sustained load at {speed} Mbps, last active probe {lastProbe}/{count}.");
        if (speed > schedule.CeilingMbps || changed > schedule.CeilingMbps)
            Check(generator.Paced, "Paced traffic was not labelled.");
        return handler.Bytes;
    }

    private sealed class VirtualClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public void Advance(TimeSpan time) => ticks += time.Ticks;
    }

    private sealed class MeteredLink(double speed) : HttpMessageHandler
    {
        public readonly VirtualClock Clock = new();
        public double Speed = speed;
        public int Requests, Reply;
        public long Bytes;
        public bool Reject, Stall;
        private readonly byte[] buffer = new byte[4 << 20];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            if (Stall) await Task.Delay(Timeout.Infinite, ct);
            if (Reject) return new(HttpStatusCode.TooManyRequests);
            int size;
            if (request.Content is { } content)
            {
                size = (int)content.Headers.ContentLength!.Value;
                await content.CopyToAsync(Stream.Null, ct);
            }
            else size = int.Parse(request.RequestUri!.Query.AsSpan(7));
            Clock.Advance(TimeSpan.FromSeconds(size * 8 / (Speed * 1e6)));
            Bytes += size + Reply;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(buffer, 0, request.Content is null ? size : Reply) };
        }
    }

    private sealed class SimulatedLink : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Yield();
            if (request.Content is not null) await request.Content.CopyToAsync(Stream.Null, ct);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[request.Content is null ? 1_000_000 : 0]) };
        }
    }

    private sealed class SlowUpload : HttpMessageHandler
    {
        public readonly TaskCompletionSource BothWriting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int requests, blocked;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Interlocked.Increment(ref requests) > 2) await Task.Delay(Timeout.Infinite, ct);
            using var stream = new PartialWrite(this);
            await request.Content!.CopyToAsync(stream, ct);
            return new(HttpStatusCode.OK);
        }

        private sealed class PartialWrite(SlowUpload owner) : MemoryStream
        {
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
            {
                if (Length > 0 && !owner.Release.Task.IsCompleted)
                {
                    if (Interlocked.Increment(ref owner.blocked) == 2) owner.BothWriting.SetResult();
                    await owner.Release.Task.WaitAsync(ct);
                }
                await base.WriteAsync(buffer, ct);
            }
        }
    }

    private sealed class LargeResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[4097]) });
    }

    private sealed class FastUpload : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Yield();
            await request.Content!.CopyToAsync(Stream.Null, ct);
            return new(HttpStatusCode.OK);
        }
    }
}
