using System.Net;

namespace LowerPING;

public sealed record TweakPlan(BoostRequest Request, LoadPlan? Upload, FramePlan? Frames);

internal sealed record TweakScope(Guid Adapter, string Type, int Index, int Index6, string Source, string Gateway,
    string Target, string? Association, string? Game, long Modified, long Size, ulong Uplink)
{
    internal bool Wireless => Type == "Wireless80211";
}

internal record TweakSample(TrialRun Run, bool ScanObserved);
internal interface ITweakHost
{
    TweakScope Scope();
    void RequireReady();
    bool GameRunning();
    Task<TweakSample> Measure(TweakKind kind, string label, CancellationToken ct);
}

internal sealed class WindowsTweakHost(TweakPlan plan, Action requireReady) : ITweakHost
{
    private readonly BoostRequest request = plan.Request;
    private TrialLink? link;

    internal static NetworkPath Route(string target)
    {
        if (!IPAddress.TryParse(target, out var ip) || !Network.IsProbeTarget(ip)) throw new ArgumentException("Select a unicast reference IP.");
        return Network.Path(ip) is { Adapter.Status: "Up", Gateway: not null, Source: not null } path
            ? path : throw new InvalidOperationException("The reference needs a stable route with a gateway.");
    }

    public TweakScope Scope()
    {
        var path = Route(request.Target);
        var adapter = path.Adapter;
        string? association = null;
        if (adapter.Type == "Wireless80211")
        {
            var wifi = WifiWindow.From(Wlan.Read(adapter.Id)) ?? throw new NotSupportedException("Cannot verify this Wi-Fi association.");
            association = $"{wifi.Bssid}/{wifi.Band}/{wifi.Channel}";
        }
        FileInfo? file = null;
        if (request.GameExecutable is { } game)
        {
            if (!LocalPath.IsSafeFile(game, ".exe", 4L * 1024 * 1024 * 1024) ||
                game.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase) ||
                game.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
                new DriveInfo(game[..3]).DriveType != DriveType.Fixed)
                throw new ArgumentException("Choose an existing local game or call executable outside Windows.");
            file = new(game);
        }
        return new(adapter.Id, adapter.Type, adapter.Index, adapter.Index6, path.Source!, path.Gateway!, path.Target,
            association, request.GameExecutable, file?.LastWriteTimeUtc.Ticks ?? 0, file?.Length ?? 0, request.UplinkBitsPerSecond);
    }

    public void RequireReady() => requireReady();
    public bool GameRunning() => Protection.RunningGame(request.GameExecutable) != null;

    public async Task<TweakSample> Measure(TweakKind kind, string label, CancellationToken ct)
    {
        var path = Route(request.Target);
        link ??= new(path);
        bool scan = kind == TweakKind.ScanBlocker;
        if (request.AutomaticWifi)
        {
            using var events = WlanWatch.TryStart(path.Adapter.Id, includeScans: true)
                ?? throw new NotSupportedException("Windows cannot report background scans on this Wi-Fi connection.");
            var quiet = await Benchmark.MeasureAsync(label, path, 300, 250, null, null, ct, link);
            return new(new(quiet, null), events.LastScan >= quiet.Start.UtcTicks &&
                events.LastScan <= quiet.Start.AddSeconds(quiet.Seconds).UtcTicks);
        }
        var idle = await Benchmark.MeasureAsync(label + " idle", path, 120, 300, null, plan.Frames, ct, link);
        if (!idle.Comparable || idle.Machine.Frames == null || idle.Local.Received < 100 || idle.Remote.Received < 100)
            return new(new(idle, null), false);
        using var watch = scan ? WlanWatch.TryStart(path.Adapter.Id, includeScans: true) : null;
        if (scan && watch == null) throw new NotSupportedException("Windows scan notifications are unavailable.");
        var busy = await Benchmark.MeasureAsync(label + " upload", path, scan ? 420 : 120, 300, plan.Upload, plan.Frames, ct, link);
        long last = watch?.LastScan ?? 0;
        return new(new(idle, busy), last >= busy.Start.UtcTicks && last <= busy.Start.AddSeconds(busy.Seconds).UtcTicks);
    }
}

internal sealed class TweakSession(Journal journal, ITweakDevice device, ITweakHost host, TweakPlan plan,
    LaneCalibration? calibration)
{
    internal const string LaneCost = "Game lane can slow local and NAS uploads and reset the selected app’s DSCP marking.";
    private readonly TweakLease lease = new(journal, device);
    private readonly Dictionary<TweakKind, double?> eligible = [];
    private readonly Dictionary<TweakKind, string> unavailable = [];
    private readonly HashSet<TweakKind> held = [];
    private volatile TweakScope? scope;
    private TemporaryPolicy[] lane = [];
    private bool tried;
    private volatile bool testing;
    internal bool Active => held.Count != 0;
    internal bool CanKeep => eligible.Count != 0;

    internal void Guard()
    {
        if (scope == null) return; // Worker monitor can start before the first route lookup returns.
        host.RequireReady();
        if (scope != host.Scope()) throw new InvalidOperationException("The adapter, route, target or game changed.");
        if (testing && host.GameRunning()) throw new OperationCanceledException("A game opened during the test.");
    }

    internal TweakStatus[] Status() => Enum.GetValues<TweakKind>().Select(kind =>
    {
        if (held.Contains(kind)) return new TweakStatus(kind, TweakPhase.On,
            kind == TweakKind.GameLane ? LaneCost : "Wi-Fi scan suppression is active.", eligible[kind]);
        if (lease.Pending(kind)) return new(kind, TweakPhase.NeedsRecovery, "The original state still needs verification.");
        if (unavailable.TryGetValue(kind, out var reason)) return new(kind, TweakPhase.Unavailable, reason);
        if (kind == TweakKind.ScanBlocker && scope is { Wireless: false }) return new(kind, TweakPhase.Unavailable, "Scan blocker needs Wi-Fi.");
        if (kind == TweakKind.GameLane && calibration?.Valid != true) return new(kind, TweakPhase.Unavailable, "Game lane needs a verified multi-connection cap on this PC.");
        return new(kind, TweakPhase.Off, kind == TweakKind.GameLane ? LaneCost : "Scan blocker is off.");
    }).ToArray();

    internal async Task<TweakResult[]> TryAsync(Action<TweakProgress> progress, CancellationToken ct)
    {
        if (tried || journal.State.HasTemporary || journal.State.Pending != null) throw new InvalidOperationException("Restore unfinished changes before testing.");
        tried = true;
        var request = plan.Request;
        TweakProtocol.Mask(request.Tweaks);
        bool automatic = request.AutomaticWifi;
        if (automatic && (request.Tweaks is not [TweakKind.ScanBlocker] || request.UplinkBitsPerSecond != 0 ||
            plan.Upload != null || plan.Frames != null))
            throw new ArgumentException("Automatic Wi-Fi trials can only test scan suppression without a transfer.");
        scope = host.Scope();
        testing = true;
        var results = new List<TweakResult>();
        int step = 0;
        try
        {
            foreach (var kind in request.Tweaks)
            {
                TweakResult result;
                try
                {
                    Guard();
                    ct.ThrowIfCancellationRequested();
                    if (kind == TweakKind.ScanBlocker && !scope.Wireless) throw new NotSupportedException("Scan blocker needs Wi-Fi.");
                    if (kind == TweakKind.GameLane)
                    {
                        if (calibration?.Valid != true) throw new NotSupportedException("Game lane needs a verified multi-connection cap on this PC.");
                        if (string.IsNullOrEmpty(scope.Game) || scope.Uplink is < 500_000 or > 1_000_000_000)
                            throw new NotSupportedException("Choose a game and supply a measured upload speed from 0.5 to 1000 Mbps.");
                        lane = calibration.Plan(scope.Game, scope.Uplink);
                    }
                    if (!automatic)
                    {
                        if (plan.Upload is not { Upload: not null, Download: null } || plan.Frames == null)
                            throw new EvidenceException("Approve an upload endpoint and budget and select a live frame capture first.");
                        plan.Upload.Validate();
                    }
                    result = await Trial(kind);
                }
                catch (OperationCanceledException ex) { result = new(kind, Outcome.Cancelled, ex.Message, null, false); }
                catch (NotSupportedException ex)
                {
                    unavailable[kind] = ex.Message;
                    result = new(kind, Outcome.InsufficientData, ex.Message, null, false);
                }
                catch (EvidenceException ex) { result = new(kind, Outcome.InsufficientData, ex.Message, null, false); }
                catch (Exception ex) { result = new(kind, Outcome.Failed, ex.Message, null, false); }
                if (lease.Pending(kind))
                    result = new(kind, Outcome.Failed, "Recovery is pending. " + result.Reason, null, false);
                else if (ct.IsCancellationRequested) result = new(kind, Outcome.Cancelled, "Test cancelled.", null, true);
                else result = result with { Restored = true };
                results.Add(result);
                if (result.Outcome is Outcome.Cancelled or Outcome.Failed)
                {
                    foreach (var skipped in request.Tweaks.Skip(results.Count))
                        results.Add(new(skipped, Outcome.Cancelled, "Stopped before testing this tweak.", null, true));
                    return results.ToArray();
                }
            }
            Guard();
            ct.ThrowIfCancellationRequested();
            foreach (var result in results.Where(r => r.Outcome == Outcome.Improved && r.Restored))
                eligible.Add(result.Kind, result.GainMs);
            return results.ToArray();
        }
        finally { testing = false; }

        async Task<TweakResult> Trial(TweakKind kind)
        {
            List<TrialRun> a = [], b = [];
            for (int pair = 1; pair <= 2; pair++)
            {
                await lease.Preflight(kind, scope.Adapter, ct);
                a.Add(await Measure(false, pair));
                try
                {
                    await lease.Apply(kind, scope.Adapter, lane, Guard, ct);
                    b.Add(await Measure(true, pair));
                    await lease.Verify(kind, ct);
                }
                finally { await Cleanup(kind); }
                ct.ThrowIfCancellationRequested();
                Guard();
                if (!TrialLink.Comparable(a.Concat(b))) throw new EvidenceException("Link or test conditions changed.");
                if (b[^1].Idle.Remote.Unanswered > a[^1].Idle.Remote.Unanswered ||
                    b[^1].Idle.Local.Unanswered > a[^1].Idle.Local.Unanswered ||
                    !automatic && (b[^1].Loaded!.Remote.Unanswered > a[^1].Loaded!.Remote.Unanswered ||
                    b[^1].Loaded!.Local.Unanswered > a[^1].Loaded!.Local.Unanswered))
                    return new(kind, Outcome.Regressed, "ICMP non-responses increased.", null, true);
            }
            if (automatic) return Decisions.WifiSession(a, b);
            var decision = Decisions.Evaluate(Profile.Competitive, a, b, kind.ToString());
            double? gain = decision.Outcome == Outcome.Improved ?
                a.Zip(b).Average(p => p.First.Loaded!.Remote.P95 - p.Second.Loaded!.Remote.P95) : null;
            return new(kind, decision.Outcome, decision.Reason, gain, true);

            async Task<TrialRun> Measure(bool candidate, int pair)
            {
                var label = (candidate ? "B" : "A") + pair;
                progress(new(candidate ? kind : null, automatic
                    ? (candidate ? "Checking Wi-Fi with scans paused" : "Checking normal Wi-Fi") + " · 75 seconds"
                    : label + (candidate ? " testing " + kind : " original") +
                    (kind == TweakKind.GameLane ? ". " + LaneCost : ""), ++step, request.Tweaks.Count * 4));
                ct.ThrowIfCancellationRequested();
                Guard();
                TweakSample sample;
                try { sample = await host.Measure(kind, label, ct); }
                catch (InvalidOperationException ex) { throw new EvidenceException(ex.Message); }
                ct.ThrowIfCancellationRequested();
                Guard();
                var run = sample.Run;
                if (automatic)
                {
                    var p = run.Idle;
                    if (run.Loaded != null || !p.Wireless || p.Adapter != scope.Adapter || p.Source != scope.Source ||
                        p.Target != scope.Target || p.Gateway != scope.Gateway || !p.Comparable || p.Seconds < 74 ||
                        p.Remote.Received < 285 || p.Local.Received < 285 || p.Remote.Errors == null || p.Local.Errors == null)
                        throw new EvidenceException("Wi-Fi changed or too few pings returned. Try again on a steady connection.");
                    if (sample.ScanObserved == candidate)
                        throw new EvidenceException(candidate ? "Windows still reported scans. The setting was restored." :
                            "No background scan was detected during normal use. There is no evidence that pausing scans will help.");
                    return run;
                }
                if (run.Loaded is not { } load || !TrialLink.Comparable([run]) || load.Adapter != scope.Adapter ||
                    load.Source != scope.Source || load.Target != scope.Target || load.Gateway != scope.Gateway ||
                    load.Wireless != scope.Wireless || !double.IsFinite(load.UploadMbps) || load.UploadMbps < .5 || load.DownloadMbps != 0 ||
                    load.Start < run.Idle.Start.AddSeconds(run.Idle.Seconds) ||
                    new[] { run.Idle, load }.Any(p => p.Seconds < 30 || p.Machine.Frames == null ||
                        !candidate && (p.Local.LossPercent > 2 || p.Remote.LossPercent > 2) ||
                        p.Remote.Received < 100 || p.Local.Received < 100 || p.Remote.Errors == null || p.Local.Errors == null))
                    throw new EvidenceException("Comparable route, controlled upload, frame or probe evidence was missing.");
                if (kind == TweakKind.GameLane)
                {
                    double fraction = load.UploadMbps * 1e6 / scope.Uplink;
                    if (!double.IsFinite(fraction) || (candidate ? fraction is < .90 or > .98 : fraction is < .99 or > 1.03))
                        throw new EvidenceException("Upload did not sustain the measured uplink or demonstrate the cap.");
                }
                else if (load.Seconds < 120 || sample.ScanObserved == candidate)
                    throw new EvidenceException("Two-minute upload windows need observed scans at baseline and none with Scan blocker.");
                return run;
            }
        }
    }

    internal async Task KeepAsync(TweakKind[] kinds, CancellationToken ct)
    {
        TweakProtocol.Mask(kinds);
        if (plan.Request.AutomaticWifi && host.GameRunning()) throw new InvalidOperationException("A game started before Boost could apply the result.");
        if (Active || kinds.Any(k => !eligible.ContainsKey(k))) throw new InvalidOperationException("A matching improved trial is required.");
        try
        {
            Guard();
            foreach (var kind in kinds)
            {
                await lease.Apply(kind, scope!.Adapter, lane, Guard, ct);
                held.Add(kind);
            }
            await VerifyAsync(ct);
        }
        catch { await EndAsync(); throw; }
    }

    internal async Task VerifyAsync(CancellationToken ct)
    {
        Guard();
        foreach (var kind in held) await lease.Verify(kind, ct);
        ct.ThrowIfCancellationRequested();
    }

    private async Task Cleanup(TweakKind kind)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await lease.Restore(kind, timeout.Token);
    }

    internal async Task RestoreAsync(TweakKind[] kinds)
    {
        foreach (var kind in kinds)
        {
            if (held.Remove(kind)) await Cleanup(kind);
            eligible.Remove(kind);
        }
    }

    internal async Task EndAsync()
    {
        if (!tried) return;
        held.Clear();
        eligible.Clear();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        await lease.RestoreAll(timeout.Token);
    }

    private sealed class EvidenceException(string message) : Exception(message);
}
