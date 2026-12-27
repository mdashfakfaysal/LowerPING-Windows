using System.Diagnostics;

namespace LowerPING;

public interface IAdapterControl
{
    Task<DriverState> Inspect(Guid id, CancellationToken ct);
    Task Set(DriverAdapter adapter, string keyword, string expected, string value, CancellationToken ct);
}

public sealed class WindowsAdapterControl : IAdapterControl
{
    public Task<DriverState> Inspect(Guid id, CancellationToken ct) => WindowsSettings.InspectAsync(id, ct);
    public Task Set(DriverAdapter adapter, string keyword, string expected, string value, CancellationToken ct) => WindowsSettings.SetAsync(adapter, keyword, expected, value, ct);
}

public sealed class Experiments(Journal journal, IAdapterControl device)
{
    public async Task<ExperimentReport> RunAsync(Change requested, Profile profile, bool withLoad,
        Func<string, CancellationToken, Task<TrialRun>> measure, Func<CancellationToken, Task> checkConnectivity,
        Action<string> progress, CancellationToken ct, bool batch = false, Action? beforeApply = null)
    {
        if (journal.State.Pending is not null) throw new InvalidOperationException("An unfinished change needs recovery.");
        if (journal.State.Retained.Length >= 128) throw new InvalidOperationException("Restore a saved setting before starting another trial.");
        var live = await device.Inspect(requested.Adapter.Id, ct);
        MatchIdentity(requested.Adapter, live.Adapter);
        if (!CandidatePlanner.Plan(live, profile, withLoad).Any(c => c.Keyword.Equals(requested.Keyword, StringComparison.OrdinalIgnoreCase) &&
            c.Before == requested.Original && c.After == requested.Applied)) throw new InvalidOperationException("The candidate is stale or unsupported for this profile.");
        var entry = new JournalEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, typeof(Experiments).Assembly.GetName().Version!.ToString(), requested);
        var a = new List<TrialRun>();
        var b = new List<TrialRun>();
        var decision = new Decision(Outcome.Failed, "Benchmark did not complete.");
        bool retained = false;
        string recovery = "No outstanding LowerPING change.";
        try
        {
            for (int pair = 1; pair <= (batch ? 4 : 2); pair++)
            {
                if (pair > 1)
                {
                    progress(pair == 3 ? "Restoring original for fresh batch confirmation" : "Restoring original for the repeat baseline");
                    await RecoverPendingAsync(ct);
                }
                await checkConnectivity(ct);
                var before = await measure($"A{pair} · original", ct);
                a.Add(before);
                if (before.Idle.Remote.Received < 100 || before.Idle.Local.Received < 100 || !TrialLink.Comparable(a.Concat(b)) || (withLoad && before.Loaded is null))
                {
                    decision = new(Outcome.InsufficientData, "Baseline did not establish two stable endpoints and comparable test conditions.");
                    break;
                }
                progress("Applying candidate and checking connectivity");
                await EnsureValue(requested, requested.Original, ct);
                beforeApply?.Invoke();
                ct.ThrowIfCancellationRequested();
                journal.Write(journal.State with { Pending = entry });
                try { await device.Set(requested.Adapter, requested.Keyword, requested.Original, requested.Applied, ct); }
                catch (DriverWriteDeclinedException)
                {
                    journal.Write(journal.State with { Pending = null });
                    throw;
                }
                await EnsureValue(requested, requested.Applied, ct);
                await checkConnectivity(ct);
                var after = await measure($"B{pair} · candidate", ct);
                b.Add(after);
                if (after.Idle.Remote.Unanswered > before.Idle.Remote.Unanswered || after.Idle.Local.Unanswered > before.Idle.Local.Unanswered ||
                    (after.Loaded is { } loaded && before.Loaded is { } original &&
                    (loaded.Remote.Unanswered > original.Remote.Unanswered || loaded.Local.Unanswered > original.Local.Unanswered)))
                {
                    decision = new(Outcome.Regressed, "Candidate trial increased ICMP non-responses.");
                    break;
                }
                if (!TrialLink.Comparable(a.Concat(b)))
                {
                    decision = new(Outcome.Inconclusive, "The route, link, counters or transfer changed during the trial.");
                    break;
                }
                if (pair % 2 != 0) continue;
                decision = pair == 2 ? Decisions.Evaluate(profile, a, b, requested.Keyword) :
                    Decisions.ConfirmBatch(profile, a, b, requested.Keyword);
                if (decision.Outcome != Outcome.Improved) break;
                if (batch && pair == 2) continue;

                await EnsureValue(requested, requested.Applied, ct);
                await checkConnectivity(ct);
                ct.ThrowIfCancellationRequested();
                journal.Write(journal.State with { Pending = null, Retained = [.. journal.State.Retained, entry] });
                retained = true;
                recovery = "Verified candidate saved. The original is available in recovery.";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { decision = new(Outcome.Cancelled, "The trial was cancelled."); }
        catch (Exception ex) { decision = new(Outcome.Failed, ex.Message); }
        finally
        {
            if (journal.State.Pending?.Id == entry.Id)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                    await RecoverPendingAsync(timeout.Token);
                    recovery = "Original value restored and verified by driver readback.";
                }
                catch (Exception ex) { recovery = "Recovery is still pending: " + ex.Message; }
            }
        }
        return Report(decision);

        ExperimentReport Report(Decision result) => new(DateTimeOffset.UtcNow, requested.Keyword, requested.Original, requested.Applied,
            result, retained, recovery, a.ToArray(), b.ToArray(), journal.State.Pending?.Id == entry.Id);
    }

    public async Task<bool> RecoverPendingAsync(CancellationToken ct)
    {
        if (journal.State.Pending is not { } pending) return false;
        await Restore(pending, ct);
        journal.Write(journal.State with { Pending = null });
        return true;
    }

    public async Task<bool> RestoreLatestAsync(CancellationToken ct)
    {
        if (await RecoverPendingAsync(ct)) return true;
        if (journal.State.Retained.LastOrDefault() is not { } previous) return false;
        journal.Write(journal.State with { Pending = previous, Retained = journal.State.Retained[..^1] });
        await RecoverPendingAsync(ct);
        return true;
    }

    private async Task Restore(JournalEntry entry, CancellationToken ct)
    {
        var change = entry.Change;
        string current = await Current(change, ct);
        if (current == change.Original) return;
        if (current != change.Applied) throw new InvalidOperationException("The property was changed outside LowerPING. Manual review is required before restoring it.");
        await SetVerified(change, current, change.Original, ct);
    }

    private async Task SetVerified(Change change, string expected, string value, CancellationToken ct)
    {
        await EnsureValue(change, expected, ct);
        await device.Set(change.Adapter, change.Keyword, expected, value, ct);
        await EnsureValue(change, value, ct);
    }

    private async Task EnsureValue(Change change, string expected, CancellationToken ct)
    {
        if (await Current(change, ct) != expected) throw new InvalidOperationException("Driver readback did not match the expected setting.");
    }

    private async Task<string> Current(Change change, CancellationToken ct)
    {
        if (!CandidatePlanner.IsAllowed(change.Keyword)) throw new InvalidOperationException("Journal contains an unsupported property.");
        var live = await device.Inspect(change.Adapter.Id, ct);
        MatchIdentity(change.Adapter, live.Adapter);
        var property = live.Properties.SingleOrDefault(x => x.Keyword.Equals(change.Keyword, StringComparison.OrdinalIgnoreCase));
        if (property is null || property.Current.Length != 1 || !property.Permits(change.Original) || !property.Permits(change.Applied))
            throw new InvalidOperationException("The driver's allowed settings changed. Manual recovery may be required.");
        return property.Current[0];
    }

    private static void MatchIdentity(DriverAdapter old, DriverAdapter live)
    {
        if (old.Id != live.Id || !live.HardwareInterface || old.DriverVersion != live.DriverVersion || old.DriverDate != live.DriverDate ||
            !old.PnPDeviceId.Equals(live.PnPDeviceId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Adapter or driver identity changed. Use the saved values for manual review.");
    }
}

public static class Protection
{
    public static readonly string[] DefaultGames = ["VALORANT-Win64-Shipping", "cs2", "FortniteClient-Win64-Shipping", "r5apex", "Overwatch", "League of Legends"];

    public static string? RunningGame(string? executable)
    {
        var custom = executable is null ? null : Path.GetFileNameWithoutExtension(executable);
        // One snapshot covers every name. Looking each name up separately enumerates all processes again.
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                string name = process.ProcessName;
                if (DefaultGames.FirstOrDefault(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known) return known;
                if (!name.Equals(custom, StringComparison.OrdinalIgnoreCase)) continue;
                try { if (string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase)) return custom; }
                catch (System.ComponentModel.Win32Exception) { return custom + " (identity unavailable)"; }
                catch (InvalidOperationException) { }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
        return null;
    }

    public static async Task CancelOnGameAsync(string? executable, Action<string> onDetected, CancellationTokenSource stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                if (RunningGame(executable) is not { } game) continue;
                stop.Cancel();
                onDetected(game);
                return;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
}

internal enum ScanOption { Background = 2, Streaming = 3 }
internal interface IScanClient : IDisposable
{
    bool Read(ScanOption option);
    void Set(ScanOption option, bool enabled);
}

internal interface ITweakDevice
{
    IScanClient Open(Guid adapter);
    Task CheckLane(TemporaryPolicy[] expected, CancellationToken ct);
    Task Install(TemporaryPolicy policy, CancellationToken ct);
    Task Remove(TemporaryPolicy policy, CancellationToken ct);
}

internal sealed class WindowsTweakDevice : ITweakDevice
{
    public IScanClient Open(Guid adapter) => new Wlan.ScanClient(adapter);
    public Task CheckLane(TemporaryPolicy[] expected, CancellationToken ct) => Qos.CheckLaneAsync(expected, ct);
    public Task Install(TemporaryPolicy policy, CancellationToken ct) => Qos.InstallAsync(policy, ct);
    public Task Remove(TemporaryPolicy policy, CancellationToken ct) => Qos.RemoveAsync(policy, ct);
}

// Only the worker holding the file lease can own scan votes. A new owner can verify, never revoke another client's votes.
internal sealed class TweakLease(Journal journal, ITweakDevice device)
{
    private IScanClient? client;
    private ScanOriginal? baseline;

    internal bool Pending(TweakKind kind) => kind == TweakKind.GameLane
        ? journal.State.Policies is { Length: > 0 } || journal.State.Qos != null : journal.State.Scan != null;

    internal async Task Preflight(TweakKind kind, Guid adapter, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Pending(kind)) throw new IOException("An unfinished tweak needs recovery.");
        if (kind == TweakKind.GameLane) { await device.CheckLane([], ct); return; }
        using var check = device.Open(adapter);
        var original = Read(check, adapter);
        if (original.Streaming && !original.Background) throw new NotSupportedException("Another Wi-Fi client already suppresses scans.");
        if (baseline != null && baseline != original) throw new NotSupportedException("Wi-Fi settings changed during testing.");
        baseline = original;
    }

    private static ScanOriginal Read(IScanClient session, Guid id) =>
        new(id, session.Read(ScanOption.Streaming), session.Read(ScanOption.Background), false, false);

    internal async Task Apply(TweakKind kind, Guid adapter, TemporaryPolicy[] lane, Action guard, CancellationToken ct)
    {
        await Preflight(kind, adapter, ct);
        if (kind == TweakKind.GameLane)
        {
            if (lane is not [{ Role: PolicyRole.Exemption }, { Role: PolicyRole.DefaultCap }])
                throw new ArgumentException("Incomplete lane policy set.");
            foreach (var template in lane)
            {
                var policy = template with { Id = Guid.NewGuid() };
                var installed = journal.State.Policies ?? [];
                await device.CheckLane(installed, ct);
                guard();
                ct.ThrowIfCancellationRequested();
                journal.Write(journal.State.Temporary([.. installed, policy], journal.State.Scan));
                try { await device.Install(policy, ct); }
                catch (PolicyNameTakenException)
                {
                    journal.Write(journal.State.Temporary(installed, journal.State.Scan));
                    throw;
                }
            }
        }
        else
        {
            var original = baseline!;
            client = device.Open(adapter);
            if (Read(client, adapter) != original) throw new NotSupportedException("The Wi-Fi scan settings changed.");
            if (!original.Streaming) Request(ScanOption.Streaming, true);
            if (original.Background) Request(ScanOption.Background, false);

            void Request(ScanOption option, bool value)
            {
                guard();
                ct.ThrowIfCancellationRequested();
                if (client.Read(option) == value) throw new NotSupportedException("The Wi-Fi setting changed before the request.");
                original = option == ScanOption.Streaming ? original with { StreamingRequested = true }
                    : original with { BackgroundRequested = true };
                journal.Write(journal.State.Temporary(journal.State.Policies ?? [], original));
                client.Set(option, value);
                if (client.Read(option) != value) throw new NotSupportedException("This driver ignored the Wi-Fi scan request.");
            }
        }
        ct.ThrowIfCancellationRequested();
        await Verify(kind, ct);
    }

    internal async Task Verify(TweakKind kind, CancellationToken ct)
    {
        if (kind == TweakKind.GameLane) await device.CheckLane(journal.State.Policies ?? [], ct);
        else if (client == null || !client.Read(ScanOption.Streaming) || client.Read(ScanOption.Background))
            throw new NotSupportedException("The driver did not maintain both Wi-Fi settings.");
    }

    private void ReleaseScan()
    {
        var scan = journal.State.Scan;
        var owner = client;
        client = null;
        if (owner != null)
        {
            // Always attempt both releases, including after a failed or interrupted set.
            try
            {
                try { if (scan?.BackgroundRequested == true) owner.Set(ScanOption.Background, scan.Background); }
                finally { if (scan?.StreamingRequested == true) owner.Set(ScanOption.Streaming, scan.Streaming); }
            }
            catch (NotSupportedException) { /* A disconnect may have reset both. Require fresh readback below. */ }
            finally { owner.Dispose(); }
        }
        if (scan == null) return;
        using (var check = device.Open(scan.Adapter))
            if (scan.StreamingRequested && check.Read(ScanOption.Streaming) != scan.Streaming ||
                scan.BackgroundRequested && check.Read(ScanOption.Background) != scan.Background)
                throw new IOException("Wi-Fi restoration is unverified. Check other clients or reconnect the original adapter.");
        journal.Write(journal.State.Temporary(journal.State.Policies ?? [], null));
    }

    internal async Task Restore(TweakKind kind, CancellationToken ct)
    {
        if (kind == TweakKind.ScanBlocker) { ReleaseScan(); return; }
        List<Exception> failures = [];
        foreach (var policy in (journal.State.Policies ?? []).OrderByDescending(p => p.Role))
        {
            try
            {
                await device.Remove(policy, ct);
                journal.Write(journal.State.Temporary(journal.State.Policies!.Where(p => p.Id != policy.Id).ToArray(), journal.State.Scan));
            }
            catch (Exception ex) { failures.Add(ex); }
        }
        if (journal.State.Qos is { } previous)
        {
            await device.Remove(previous, ct);
            journal.Write(journal.State with { Qos = null });
        }
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    internal async Task RestoreAll(CancellationToken ct)
    {
        try { await Restore(TweakKind.ScanBlocker, ct); }
        finally { await Restore(TweakKind.GameLane, ct); }
    }
}

public static class TemporaryRecovery
{
    public static Task<bool> RestoreAsync(Journal journal, CancellationToken ct) =>
        RestoreAsync(journal, new WindowsTweakDevice(), ct);

    internal static async Task<bool> RestoreAsync(Journal journal, ITweakDevice device, CancellationToken ct)
    {
        bool pending = journal.State.HasTemporary;
        if (pending) await new TweakLease(journal, device).RestoreAll(ct);
        return pending;
    }
}
