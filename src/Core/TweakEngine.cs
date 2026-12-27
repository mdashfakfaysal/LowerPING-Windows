using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace LowerPING;

internal sealed record TweakReply(TweakProgress? Progress = null, TweakResult[]? Results = null, TweakStatus[]? Status = null,
    string? Error = null, bool Done = false);

internal static class TweakProtocol
{
    internal const byte Cancel = 0, Restore = 4, Status = 8;
    internal static byte Mask(IReadOnlyList<TweakKind> kinds)
    {
        if (kinds.Count is < 1 or > 2 || kinds.Any(k => !Enum.IsDefined(k)) || kinds.Distinct().Count() != kinds.Count)
            throw new ArgumentException("Select each supported tweak at most once.");
        return (byte)kinds.Sum(k => 1 << (int)k);
    }

    internal static async Task Send(Stream pipe, TweakReply reply)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply) + "\n"), deadline.Token);
    }
}

public static class TweakWorker
{
    public static Task RunAsync(Stream pipe, Journal journal, TweakPlan plan, LaneCalibration? calibration, Action requireReady,
        CancellationToken ct) => ServeAsync(pipe, new(journal, new WindowsTweakDevice(), new WindowsTweakHost(plan, requireReady), plan, calibration), ct);

    public static Task ReportFailureAsync(Stream pipe, string reason) => TweakProtocol.Send(pipe, new(Error: reason, Done: true));

    // Only a mask can come back across the pipe. The privilege boundary never accepts a decision or a new path.
    internal static async Task ServeAsync(Stream pipe, TweakSession session, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var commands = Channel.CreateBounded<byte>(1);
        var reader = Receive();
        var guard = Monitor();
        string? failure = null;
        try
        {
            var results = await session.TryAsync(p => TweakProtocol.Send(pipe, new(Progress: p)).GetAwaiter().GetResult(), stop.Token);
            await TweakProtocol.Send(pipe, new(Results: results, Status: session.Status(), Done: !session.CanKeep));
            if (!session.CanKeep) return;
            using var decision = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            decision.CancelAfter(TimeSpan.FromMinutes(2));
            while (true)
            {
                var token = session.Active ? stop.Token : decision.Token;
                var pending = commands.Reader.ReadAsync(token).AsTask();
                while (session.Active && !pending.IsCompleted)
                {
                    try { await pending.WaitAsync(TimeSpan.FromSeconds(30), token); }
                    catch (TimeoutException) { await session.VerifyAsync(token); }
                }
                byte command = await pending;
                token.ThrowIfCancellationRequested();
                var kinds = Enum.GetValues<TweakKind>().Where(k => (command & (1 << (int)k)) != 0).ToArray();
                switch (command)
                {
                    case >= 1 and <= 3: await session.KeepAsync(kinds, stop.Token); break;
                    case >= 5 and <= 7: await session.RestoreAsync(kinds); break;
                    case TweakProtocol.Status: await session.VerifyAsync(stop.Token); break;
                    default: throw new InvalidDataException("Invalid tweak command.");
                }
                bool done = !session.Active && command is >= 5 and <= 7;
                await TweakProtocol.Send(pipe, new(Status: session.Status(), Done: done));
                if (done) return;
            }
        }
        catch (Exception ex) { failure = ex.Message; }
        finally
        {
            await stop.CancelAsync();
            try { await session.EndAsync(); }
            finally { await Task.WhenAll(reader, guard); }
        }
        // Deliver verified post-rollback status even when an automatic stop races the next UI request.
        await TweakProtocol.Send(pipe, new(Status: session.Status(), Error: failure, Done: true));

        async Task Receive()
        {
            byte[] buffer = new byte[1];
            try
            {
                while (await pipe.ReadAsync(buffer, stop.Token) != 0 && buffer[0] != TweakProtocol.Cancel)
                    if (!commands.Writer.TryWrite(buffer[0])) break;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
            finally { await stop.CancelAsync(); }
        }

        async Task Monitor()
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                while (await timer.WaitForNextTickAsync(stop.Token)) session.Guard();
            }
            catch (Exception) { await stop.CancelAsync(); }
        }
    }
}

/// <summary>One engine per window. The frontend supplies its current selection again before Keep.</summary>
public sealed class TweakEngine(Func<BoostRequest> current, Func<BoostRequest, CancellationToken, Task<Stream>> connect,
    Func<TweakStatus[]> initialStatus) : ITweakEngine, IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly CancellationTokenSource closing = new();
    private Stream? pipe;
    private StreamReader? reader;
    private BoostRequest? tested;
    private TweakStatus[]? last;
    private bool disposed;

    public async Task<IReadOnlyList<TweakResult>> TryAsync(BoostRequest request, IProgress<TweakProgress> progress, CancellationToken ct)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, closing.Token);
        ct = operation.Token;
        await gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (last?.Any(s => s.Phase == TweakPhase.On) == true) throw new InvalidOperationException("Restore active tweaks before testing.");
            await CloseSession();
            var snapshot = request with { Tweaks = request.Tweaks.ToArray() };
            TweakProtocol.Mask(snapshot.Tweaks);
            ct.ThrowIfCancellationRequested();
            try { pipe = await connect(snapshot, ct); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return snapshot.Tweaks.Select(k => new TweakResult(k, Outcome.Cancelled, "Administrator consent was declined.", null, true)).ToArray();
            }
            reader = new(pipe, Encoding.UTF8, leaveOpen: true);
            tested = snapshot;
            var reply = await Exchange(null, progress, ct);
            return reply.Results ?? throw new IOException("No trial results received.");
        }
        finally { gate.Release(); }
    }

    public async Task<IReadOnlyList<TweakStatus>> StatusAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (pipe != null)
            {
                try { await Exchange(TweakProtocol.Status, null, ct); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                { /* Exchange invalidated the session and flagged unverified changes. */ }
            }
            // Use the current route again once a verified session has ended.
            if (pipe == null && last?.Any(s => s.Phase is TweakPhase.On or TweakPhase.NeedsRecovery) != true)
                return initialStatus();
            return last?.ToArray() ?? initialStatus();
        }
        finally { gate.Release(); }
    }

    public async Task KeepAsync(IReadOnlyList<TweakKind> tweaks, CancellationToken ct)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, closing.Token);
        ct = operation.Token;
        await gate.WaitAsync(ct);
        try
        {
            byte mask = TweakProtocol.Mask(tweaks);
            var live = current();
            if (tested == null || tested.AutomaticWifi != live.AutomaticWifi || tested.Target != live.Target || tested.GameExecutable != live.GameExecutable ||
                tested.UplinkBitsPerSecond != live.UplinkBitsPerSecond || tweaks.Any(k => !live.Tweaks.Contains(k)))
            {
                if (pipe != null) await Exchange(TweakProtocol.Restore | 3, null, CancellationToken.None);
                throw new InvalidOperationException("Repeat Boost for the current target and game.");
            }
            await Exchange(mask, null, ct);
        }
        finally { gate.Release(); }
    }

    public async Task RestoreAsync(IReadOnlyList<TweakKind> tweaks, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            byte mask = TweakProtocol.Mask(tweaks);
            if (pipe != null) await Exchange((byte)(TweakProtocol.Restore | mask), null, CancellationToken.None);
            if (last?.Any(s => tweaks.Contains(s.Kind) && s.Phase == TweakPhase.NeedsRecovery) == true)
                throw new IOException("Recovery still needs verification by the service.");
        }
        finally { gate.Release(); }
    }

    private async Task<TweakReply> Exchange(byte? command, IProgress<TweakProgress>? progress, CancellationToken ct)
    {
        var stream = pipe ?? throw new InvalidOperationException("Run Boost before keeping a tweak.");
        using var cancel = ct.Register(() => Cancel(stream));
        try
        {
            if (command.HasValue)
            {
                try { await stream.WriteAsync(new byte[] { command.Value }); }
                catch (IOException) { /* There may be a final rollback receipt waiting in the pipe. */ }
            }
            while (await reader!.ReadLineAsync() is { } line)
            {
                if (line.Length > 512_000) throw new InvalidDataException("Oversized worker message.");
                var reply = JsonSerializer.Deserialize<TweakReply>(line) ?? throw new IOException("Empty worker message.");
                if (reply.Progress != null) { progress?.Report(reply.Progress); continue; }
                last = reply.Status ?? throw new IOException(reply.Error ?? "No verified tweak status.");
                if (reply.Done) Disconnect();
                ct.ThrowIfCancellationRequested();
                if (reply.Error != null) throw new IOException(reply.Error);
                return reply;
            }
            throw new IOException("The worker exited. Recovery will check unfinished changes.");
        }
        catch
        {
            if (pipe != null)
            {
                last = Enum.GetValues<TweakKind>().Select(k => new TweakStatus(k, TweakPhase.NeedsRecovery,
                    "The worker stopped before restoration could be confirmed.")).ToArray();
                await CloseSession();
            }
            ct.ThrowIfCancellationRequested();
            throw;
        }
    }

    private static void Cancel(Stream stream)
    {
        try { stream.WriteByte(TweakProtocol.Cancel); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }

    private async Task CloseSession()
    {
        if (pipe == null) return;
        Cancel(pipe);
        try { while (await reader!.ReadLineAsync() != null) { } }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        finally { Disconnect(); }
    }

    private void Disconnect()
    {
        reader?.Dispose();
        pipe?.Dispose();
        reader = null;
        pipe = null;
        tested = null;
    }

    public async ValueTask DisposeAsync()
    {
        // Wake a long upload/scan window before waiting for the in-flight operation to finish cleanup.
        await closing.CancelAsync();
        await gate.WaitAsync();
        try
        {
            disposed = true;
            try
            {
                if (pipe != null && last?.Any(s => s.Phase == TweakPhase.On) == true)
                    await Exchange(TweakProtocol.Restore | 3, null, CancellationToken.None);
            }
            finally { await CloseSession(); }
        }
        finally { gate.Release(); }
    }
}
