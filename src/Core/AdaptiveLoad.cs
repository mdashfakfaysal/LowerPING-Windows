using System.Diagnostics;
using System.Net;

namespace LowerPING;

internal sealed partial class LoadGenerator
{
    private Transfer[] transfers = [];
    private int remoteStarted, localStarted;
    private bool hasGateway;
    private IProgress<LoadProgress>? progress;
    internal long PayloadBytes => Used;
    internal bool Adaptive => transfers.Length > 0;
    internal string Description => (Paced ? "Budget-paced bursts. " : "HTTP transfers. ") +
        "Latency applies only to the achieved traffic. Saturation and queueing at higher rates are unknown.";
    internal LoadSchedule? Schedule => transfers.SingleOrDefault()?.Schedule;
    internal bool Paced => transfers.Any(t => t.Paced);
    internal bool RateLimited { get; private set; }
    private int Started => hasGateway ? Math.Min(Volatile.Read(ref remoteStarted), Volatile.Read(ref localStarted))
        : Volatile.Read(ref remoteStarted);

    internal async Task PrepareAsync(int count, int intervalMs, IProgress<LoadProgress>? reporter, CancellationToken ct,
        TimeProvider? clock = null)
    {
        ct.ThrowIfCancellationRequested();
        progress = reporter;
        var directions = plan.Directions().ToArray();
        int minimum = LoadSchedule.MinimumMiB(count, intervalMs, directions.Length);
        if (plan.BudgetMiB < minimum)
            throw new InvalidOperationException($"Allow at least {minimum} MiB for this phase including calibration. No load started.");
        long share = (long)plan.BudgetMiB * MiB / directions.Length;
        transfers = directions.Select(d => new Transfer(this, d.Plan.Upload ?? d.Plan.Download!,
            d.Plan.Upload is not null, clock ?? TimeProvider.System)).ToArray();
        foreach (var transfer in transfers)
        {
            Report();
            await transfer.CalibrateAsync(share, count, intervalMs, ct);
            Report();
        }
        ready = true;
    }

    private void Report()
    {
        if (transfers.Length == 1)
            progress?.Report(new(plan.Upload is null ? "Download" : "Upload", Started, Used, Schedule, Paced));
    }

    internal void Advance(bool gateway, int count)
    {
        if (gateway) Volatile.Write(ref localStarted, count);
        else Volatile.Write(ref remoteStarted, count);
        if (count == Started) Report();
    }

    internal void StartAdaptive(bool gateway, CancellationToken ct)
    {
        hasGateway = gateway;
        accepted = false;
        BeginMeasurement();
        loading = PumpAsync(ct);
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
        await Task.WhenAll(transfers.Select(Pump));

        async Task Pump(Transfer transfer)
        {
            try
            {
                while (!linked.IsCancellationRequested)
                {
                    var delay = await transfer.StepAsync(Started, linked.Token);
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, linked.Token);
                }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            catch (InvalidOperationException ex)
            {
                Interlocked.CompareExchange(ref problem, ex.Message, null);
                linked.Cancel();
            }
        }
    }

    // A step is one bounded HTTP exchange. A simulated clock can drive these same
    // exchanges without sleeping or requiring a network adapter.
    internal Task<TimeSpan> StepAsync(int direction, int probesStarted, CancellationToken ct) =>
        transfers[direction].StepAsync(probesStarted, ct);

    private sealed class Transfer(LoadGenerator owner, Uri endpoint, bool upload, TimeProvider clock)
    {
        private readonly byte[] buffer = new byte[64 * 1024];
        private long spent;
        private double bytesPerSecond;
        public LoadSchedule? Schedule { get; private set; }
        public bool Paced { get; private set; }

        public async Task CalibrateAsync(long share, int count, int intervalMs, CancellationToken ct)
        {
            // Throw away the handshake time when a larger sample is available.
            foreach (int size in new[] { 64 * 1024, 256 * 1024, 704 * 1024 })
            {
                double elapsed = await ExchangeAsync(size, ct);
                if (elapsed >= .25) break;
            }
            Schedule = LoadSchedule.Plan(new(spent, bytesPerSecond * 8 / 1e6), share, count, intervalMs);
            Paced = Schedule.Paced;
            spent = 0;
        }

        public async Task<TimeSpan> StepAsync(int probesStarted, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var schedule = Schedule!;
            long allowance = schedule.BytesPerProbe * Math.Min(schedule.Probes, probesStarted) - spent;
            long available = allowance - (upload ? LoadSchedule.ReplyReserve : 0);
            if (available < LoadSchedule.MinimumBlock)
            {
                if (probesStarted > 0) Paced = true;
                return TimeSpan.FromMilliseconds(10);
            }

            // No saved-up burst after a slow exchange. Re-evaluate on every reply.
            double ceiling = schedule.CeilingMbps * 125000;
            double target = Math.Min(bytesPerSecond * .35, ceiling * .18);
            int length = (int)Math.Min(available, Math.Clamp(target, LoadSchedule.MinimumBlock, 4 * MiB));
            long before = spent;
            double elapsed = await ExchangeAsync(length, ct);
            double pause = (spent - before) / ceiling - elapsed;
            if (pause <= 0) return TimeSpan.Zero;
            Paced = true;
            return TimeSpan.FromSeconds(pause);
        }

        private async Task<double> ExchangeAsync(int length, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = timeout.Token;
            void Touch() => timeout.CancelAfter(TimeSpan.FromSeconds(10));
            Touch();
            long start = clock.GetTimestamp();
            int body = 0;
            try
            {
                Uri uri = endpoint;
                if (!upload && endpoint.IsDefaultPort && endpoint.Host == "speed.cloudflare.com" &&
                    endpoint.AbsolutePath == "/__down" && endpoint.Query.StartsWith("?bytes=", StringComparison.Ordinal) &&
                    long.TryParse(endpoint.Query.AsSpan(7), out _))
                    uri = new UriBuilder(endpoint) { Query = $"bytes={length}" }.Uri;
                using var request = new HttpRequestMessage(upload ? HttpMethod.Post : HttpMethod.Get, uri);
                if (upload)
                {
                    request.Content = new UploadContent(length, bytes =>
                    {
                        owner.RecordUpload(bytes);
                        body += bytes;
                        spent += bytes;
                        Touch();
                    });
                    request.Content.Headers.ContentType = new("application/octet-stream");
                }
                using var response = await owner.http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    owner.RateLimited = true;
                    throw new InvalidOperationException("HTTP 429. The endpoint limited requests. Wait before trying again.");
                }
                response.EnsureSuccessStatusCode();
                if (upload && response.Content.Headers.ContentLength > 4096)
                    throw new InvalidOperationException("Upload response exceeded 4 KiB.");
                using var stream = await response.Content.ReadAsStreamAsync(token);
                int limit = upload ? LoadSchedule.ReplyReserve : length;
                int received = 0;
                while (received < limit)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit - received)), token);
                    if (read == 0) break;
                    Touch();
                    received += read;
                    spent += read;
                    if (upload) Interlocked.Add(ref owner.responses, read);
                    else
                    {
                        body += read;
                        Interlocked.Add(ref owner.down, read);
                        owner.receive.Mark(Stopwatch.GetTimestamp());
                    }
                }
                if (upload && received > 4096) throw new InvalidOperationException("Upload response exceeded 4 KiB.");
                if (body == 0 || (upload && body != length))
                    throw new InvalidOperationException("The endpoint did not transfer the requested payload.");
                if (upload) owner.accepted = true;
                double elapsed = Math.Max(.000001, clock.GetElapsedTime(start).TotalSeconds);
                bytesPerSecond = body / elapsed;
                return elapsed;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                throw new InvalidOperationException(timeout.IsCancellationRequested
                    ? "Controlled load stalled for ten seconds." : $"Controlled load failed ({ex.GetType().Name}).", ex);
            }
        }
    }
}
