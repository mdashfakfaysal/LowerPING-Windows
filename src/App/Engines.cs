namespace LowerPING.App;

// Offline fixture. Shots use only this series and don't need a simulated tweak engine.
internal static class Fixture
{
    public static Reading Point(DateTimeOffset at, int tick)
    {
        var random = new Random(unchecked(tick * tick * 7193 + 193));
        double local = 6 + 3 * random.NextDouble();
        double remote = 61 + 6 * random.NextDouble() + 2 * Math.Sin(tick / 8d);
        int phase = tick % 97;
        if (phase < 9) remote += (5 - Math.Abs(4 - phase)) * (6 + random.NextDouble());
        return new(at, new(at, local, "Demo"), new(at, remote, "Demo"), "Demo");
    }
}

internal sealed class SimulatedTweakEngine : ITweakEngine
{
    private readonly Dictionary<TweakKind, double> eligible = [], kept = [];

    public Task<IReadOnlyList<TweakStatus>> StatusAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TweakStatus>>([.. Enum.GetValues<TweakKind>().Select(k =>
            kept.TryGetValue(k, out double gain) ? new TweakStatus(k, TweakPhase.On, "On in this demo.", gain)
                : new TweakStatus(k, TweakPhase.Off, "Off"))]);

    public async Task<IReadOnlyList<TweakResult>> TryAsync(BoostRequest request, IProgress<TweakProgress> progress, CancellationToken ct)
    {
        eligible.Clear();
        List<TweakResult> results = [];
        int steps = request.Tweaks.Count + 2;
        progress.Report(new(null, "Measuring how it is now", 1, steps));
        await Task.Delay(750, ct);
        foreach (var kind in request.Tweaks)
        {
            progress.Report(new(kind, kind == TweakKind.GameLane ? "Testing Game lane" : "Testing Scan blocker", results.Count + 2, steps));
            await Task.Delay(1000, ct);
            results.Add(request.AutomaticWifi ? new(kind, Outcome.Improved, "Example only. Slow Wi-Fi pings decreased.", 4.2, true) : kind == TweakKind.GameLane
                ? new(kind, Outcome.Improved, "Slow pings improved in the demo.", 13.6, true)
                : new(kind, Outcome.Inconclusive, "No clear difference in the demo.", null, true));
        }
        progress.Report(new(null, "Checking the result", steps, steps));
        await Task.Delay(750, ct);
        foreach (var result in results)
            if (result is { Outcome: Outcome.Improved, GainMs: double gain }) eligible[result.Kind] = gain;
        return results;
    }

    public Task KeepAsync(IReadOnlyList<TweakKind> tweaks, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!tweaks.All(eligible.ContainsKey)) throw new InvalidOperationException("Run a successful test first.");
        foreach (var k in tweaks) kept[k] = eligible[k];
        eligible.Clear();
        return Task.CompletedTask;
    }

    public Task RestoreAsync(IReadOnlyList<TweakKind> tweaks, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var k in tweaks) kept.Remove(k);
        eligible.Clear();
        return Task.CompletedTask;
    }
}
