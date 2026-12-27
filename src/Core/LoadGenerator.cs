using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace LowerPING;

internal sealed partial class LoadGenerator : IAsyncDisposable
{
    private const int MiB = 1024 * 1024;
    private readonly HttpClient http;
    private readonly LoadPlan plan;
    private readonly CancellationTokenSource stop = new();
    private Task? loading;
    private long remaining, responses;
    private long measuredAt;
    private readonly TransferProgress receive = new(), send = new();
    private long Used => Interlocked.Read(ref down) + Interlocked.Read(ref up) + Interlocked.Read(ref responses);
    private long down, up, warmDown, warmUp;
    private volatile bool accepted;
    private bool ready;
    private string? problem;
    public long DownloadBytes => Interlocked.Read(ref down) - warmDown;
    public long UploadBytes => Interlocked.Read(ref up) - warmUp;
    public string? Problem => Volatile.Read(ref problem);

    public LoadGenerator(LoadPlan plan, HttpMessageHandler handler)
    {
        plan.Validate();
        this.plan = plan;
        remaining = plan.BudgetMiB * (long)MiB;
        http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    public LoadGenerator(LoadPlan plan, NetworkPath path) : this(plan, new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(5),
            MaxConnectionsPerServer = 4, MaxResponseDrainSize = 0,
            ConnectCallback = async (context, ct) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
                foreach (var address in addresses.Where(Network.IsProbeTarget))
                {
                    if (Network.BestInterface(address) != (address.AddressFamily == AddressFamily.InterNetwork ? path.Adapter.Index : path.Adapter.Index6)) continue;
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        var route = Network.Path(address);
                        if (route?.Adapter.Id != path.Adapter.Id || !IPAddress.TryParse(route.Source, out var source)) { socket.Dispose(); continue; }
                        socket.Bind(new IPEndPoint(source, 0));
                        await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (SocketException) { socket.Dispose(); }
                    catch { socket.Dispose(); throw; }
                }
                throw new IOException("The load endpoint is unreachable on the reference adapter.");
            }
        }) { }

    public async Task WarmUpAsync(double seconds, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        loading = RunAsync(ct);
        while ((plan.Download is not null && DownloadBytes == 0) || (plan.Upload is not null && !accepted))
        {
            await WaitAsync(50);
            if (Stopwatch.GetElapsedTime(start).TotalSeconds > 15)
                throw new InvalidOperationException("Controlled load failed to start in every configured direction within 15 seconds.");
        }

        long initial = Used;
        long ramp = Stopwatch.GetTimestamp();
        await WaitAsync(1500);
        long used = Used;
        double rate = Math.Max(used / Stopwatch.GetElapsedTime(start).TotalSeconds,
            (used - initial) / Stopwatch.GetElapsedTime(ramp).TotalSeconds);
        CheckBudget(plan.BudgetMiB, used, rate, seconds);
        ready = true;

        async Task WaitAsync(int milliseconds)
        {
            await Task.WhenAny(loading, Task.Delay(milliseconds, ct));
            ct.ThrowIfCancellationRequested();
            if (!loading.IsCompleted) return;
            await loading;
            if (Problem == ExhaustedMessage)
                CheckBudget(plan.BudgetMiB, Used,
                    (Used) / Stopwatch.GetElapsedTime(start).TotalSeconds, seconds);
            throw new InvalidOperationException(Problem ?? "Controlled load stopped during warm-up.");
        }
    }

    internal static void CheckBudget(int budgetMiB, long used, double bytesPerSecond, double seconds)
    {
        double needed = Math.Ceiling((used + bytesPerSecond * seconds * 1.15) / MiB);
        if (needed <= budgetMiB) return;
        string action = needed > 8192 ? "Try a shorter test or one direction." : "Choose a shorter test or approve a larger budget.";
        throw new InvalidOperationException($"Warm-up suggests {bytesPerSecond * 8 / 1e6:F1} Mbps and about {needed:N0} MiB including headroom, over the {budgetMiB:N0} MiB limit. {action}");
    }

    public void BeginMeasurement()
    {
        if (Problem is { } error) throw new InvalidOperationException(error);
        if (!ready) throw new InvalidOperationException("Wait for load warm-up and the budget check before measuring.");
        ready = false;
        warmDown = DownloadBytes;
        warmUp = UploadBytes;
        measuredAt = Stopwatch.GetTimestamp();
        receive.Reset(measuredAt);
        send.Reset(measuredAt);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
        var tasks = new List<Task>(4);
        if (plan.Download is not null) tasks.AddRange(Enumerable.Range(0, 2).Select(_ => RunDirection(plan.Download, false, linked)));
        if (plan.Upload is not null) tasks.AddRange(Enumerable.Range(0, 2).Select(_ => RunDirection(plan.Upload, true, linked)));
        var complete = Task.WhenAll(tasks);
        long previousDown = 0, previousUp = 0;
        while (await Task.WhenAny(complete, Task.Delay(10000, linked.Token)) != complete && !linked.IsCancellationRequested)
        {
            long currentDown = Interlocked.Read(ref down), currentUp = Interlocked.Read(ref up);
            if ((plan.Download is not null && currentDown == previousDown) || (plan.Upload is not null && currentUp == previousUp))
            {
                Interlocked.CompareExchange(ref problem, "A configured transfer stalled for ten seconds.", null);
                linked.Cancel();
                break;
            }
            previousDown = currentDown;
            previousUp = currentUp;
        }
        await complete;
    }

    private async Task RunDirection(Uri uri, bool upload, CancellationTokenSource linked)
    {
        var ct = linked.Token;
        var buffer = new byte[64 * 1024];
        int length = buffer.Length;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (upload && !Reserve(length)) return;
                using var request = new HttpRequestMessage(upload ? HttpMethod.Post : HttpMethod.Get, uri);
                if (upload) request.Content = new UploadContent(length, RecordUpload);
                long started = Stopwatch.GetTimestamp();
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                if (upload)
                {
                    const int limit = 4096;
                    if (response.Content.Headers.ContentLength > limit) { Fail("Upload response exceeded 4 KiB."); return; }
                    using var reply = await response.Content.ReadAsStreamAsync(ct);
                    int received = 0;
                    while (true)
                    {
                        int allowance = limit + 1 - received;
                        if (!Reserve(allowance)) return;
                        int count = await reply.ReadAsync(buffer.AsMemory(0, allowance), ct);
                        Interlocked.Add(ref remaining, allowance - count);
                        if (count == 0) break;
                        Interlocked.Add(ref responses, count);
                        received += count;
                        if (received > limit) { Fail("Upload response exceeded 4 KiB."); return; }
                    }
                    accepted = true;
                    double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
                    if (seconds < .5) length = Math.Min(length * 2, MiB);
                    else if (seconds > 2) length = Math.Max(length / 2, buffer.Length);
                    continue;
                }
                using var stream = await response.Content.ReadAsStreamAsync(ct);
                long size = 0;
                while (!ct.IsCancellationRequested)
                {
                    if (!Reserve(buffer.Length)) return;
                    int read = await stream.ReadAsync(buffer, ct);
                    Interlocked.Add(ref remaining, buffer.Length - read);
                    if (read == 0) break;
                    Interlocked.Add(ref down, read);
                    receive.Mark(Stopwatch.GetTimestamp());
                    size += read;
                }
                if (size == 0 && !ct.IsCancellationRequested) throw new IOException("The download endpoint returned an empty body.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
        {
            if (!ct.IsCancellationRequested) Fail("Controlled load failed: " + ex.GetType().Name);
        }

        bool Reserve(int bytes)
        {
            if (Interlocked.Add(ref remaining, -bytes) >= 0) return true;
            Fail(ExhaustedMessage);
            return false;
        }

        void Fail(string message)
        {
            Interlocked.CompareExchange(ref problem, message, null);
            linked.Cancel();
        }
    }

    private const string ExhaustedMessage = "Payload budget exhausted. Use a shorter test or approve a larger budget.";

    private void RecordUpload(int bytes)
    {
        Interlocked.Add(ref up, bytes);
        send.Mark(Stopwatch.GetTimestamp());
    }

    private sealed class UploadContent(int length, Action<int> written) : HttpContent
    {
        private static readonly byte[] Chunk = new byte[8192];
        private int started;

        protected override bool TryComputeLength(out long size) { size = length; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            if (Interlocked.Exchange(ref started, 1) != 0) throw new IOException("A retry would reuse the upload budget.");
            for (int offset = 0; offset < length; offset += Chunk.Length)
            {
                int size = Math.Min(Chunk.Length, length - offset);
                await stream.WriteAsync(Chunk.AsMemory(0, size), ct);
                written(size);
            }
        }
    }

    internal sealed class TransferProgress
    {
        private long last, gap;

        public void Reset(long start)
        {
            lock (this) { last = start; gap = 0; }
        }

        public void Mark(long now)
        {
            lock (this)
            {
                gap = Math.Max(gap, now - last);
                last = Math.Max(last, now);
            }
        }

        public bool Stalled(long start, long end)
        {
            lock (this)
            {
                double limit = Math.Clamp(Stopwatch.GetElapsedTime(start, end).TotalSeconds / 2, 1.5, 10);
                return Math.Max(gap, end - last) >= limit * Stopwatch.Frequency;
            }
        }
    }

    public async Task StopAsync()
    {
        if (measuredAt != 0)
        {
            long end = Stopwatch.GetTimestamp();
            if ((plan.Download is not null && receive.Stalled(measuredAt, end)) ||
                (plan.Upload is not null && send.Stalled(measuredAt, end)))
                Interlocked.CompareExchange(ref problem, "A configured transfer stalled during measurement.", null);
            measuredAt = 0;
        }
        stop.Cancel();
        if (loading is not null) await loading;
        if (Adaptive && plan.Upload is not null && !accepted)
            Interlocked.CompareExchange(ref problem, "No completed upload response during measurement.", null);
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(); }
        finally { http.Dispose(); stop.Dispose(); }
    }
}
