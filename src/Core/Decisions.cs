namespace LowerPING;

public enum Outcome { Improved, Regressed, Inconclusive, InsufficientData, Cancelled, Failed }
public record Decision(Outcome Outcome, string Reason);
public record ExperimentReport(DateTimeOffset At, string Setting, string Before, string After, Decision Decision, bool Retained,
    string Recovery, TrialRun[] A, TrialRun[] B, bool RecoveryPending = false);

public static class Decisions
{
    public static Decision Evaluate(Profile profile, IReadOnlyList<TrialRun> baseline, IReadOnlyList<TrialRun> candidate, string keyword = "")
    {
        if (baseline.Count != 2 || candidate.Count != 2) return new(Outcome.InsufficientData, "Two baseline and two candidate trials are required.");
        var pairs = baseline.Zip(candidate).SelectMany(x => x.First.Loaded is { } a && x.Second.Loaded is { } b
            ? new[] { (x.First.Idle, x.Second.Idle, false), (a, b, true) } : [(x.First.Idle, x.Second.Idle, false)]).ToArray();
        if (!TrialLink.Comparable(baseline.Concat(candidate)))
            return new(Outcome.Inconclusive, "The route, link, counters, or load generator changed during the trial.");

        var comparisons = pairs.Select(p => ComparePhase(profile, p.Item1, p.Item2, p.Item3))
            .Append(CompareLatency(pairs.Where(p => !p.Item3).Select(p => (p.Item1, p.Item2)).ToArray()))
            .Append(CompareLatency(pairs.Where(p => p.Item3).Select(p => (p.Item1, p.Item2)).ToArray())).ToArray();
        foreach (var outcome in new[] { Outcome.Regressed, Outcome.InsufficientData, Outcome.Inconclusive })
            if (comparisons.FirstOrDefault(d => d?.Outcome == outcome) is { } decision) return decision;

        if (pairs.Count(p => p.Item3) != 2) return new(Outcome.InsufficientData, "Idle-only screening is complete. A comparable loaded test is required to keep a NIC setting.");
        return Improvement(baseline, candidate, keyword);
    }

    public static Decision ConfirmBatch(Profile profile, IReadOnlyList<TrialRun> baseline, IReadOnlyList<TrialRun> candidate, string keyword)
    {
        if (baseline.Count != 4 || candidate.Count != 4)
            return new(Outcome.InsufficientData, "Batch retention requires a fresh two-pair confirmation.");
        foreach (int offset in new[] { 0, 2 })
        {
            var result = Evaluate(profile, baseline.Skip(offset).Take(2).ToArray(), candidate.Skip(offset).Take(2).ToArray(), keyword);
            if (result.Outcome != Outcome.Improved) return result;
        }

        if (!TrialLink.Comparable(baseline.Concat(candidate)))
            return new(Outcome.Inconclusive, "The path or link changed between screening and confirmation.");
        DateTimeOffset? previous = null;
        foreach (var (a, b) in baseline.Zip(candidate))
        foreach (var phase in new[] { a.Idle, a.Loaded!, b.Idle, b.Loaded! })
        {
            if (!(phase.Seconds > 0) || (previous.HasValue && phase.Start < previous))
                return new(Outcome.InsufficientData, "Batch confirmation needs separate, ordered measurements.");
            previous = phase.Start.AddSeconds(phase.Seconds);
        }
        return Improvement(baseline, candidate, keyword);
    }

    private static Decision Improvement(IReadOnlyList<TrialRun> baseline, IReadOnlyList<TrialRun> candidate, string keyword)
    {
        bool idle = CandidatePlanner.TargetsIdle(keyword);
        string phase = idle ? "Idle" : "Loaded";
        string trials = baseline.Count == 4 ? "screening and confirmation" : "both trials";
        foreach (bool local in new[] { false, true })
        {
            ProbeStatistics Select(TrialRun run)
            {
                var sample = idle ? run.Idle : run.Loaded!;
                return local ? sample.Local : sample.Remote;
            }
            var repeated = baseline.Select(Select).Zip(candidate.Select(Select)).ToArray();
            bool Better(Func<ProbeStatistics, double?> value, Func<ProbeErrors, double> error)
            {
                var values = repeated.Select(p => value(p.First)!.Value).ToArray();
                double drift = values.Max() - values.Min();
                return repeated.All(p => Gain(value(p.First)!.Value, value(p.Second)!.Value, local ? .2 : 1,
                    Math.Max(drift, GainErrors * Error(p.First, p.Second, error))));
            }
            bool better95 = Better(p => p.P95, e => e.P95);
            bool better99 = Better(p => p.P99, e => e.P99);
            if (better95 || better99) return new(Outcome.Improved, $"{phase} {(local ? "gateway" : "reference")} {(better95 && better99 ? "p95 and p99" : better95 ? "p95" : "p99")} improved in {trials} beyond the effect floor and baseline drift.");
        }
        return new(Outcome.Inconclusive, $"{phase} latency did not improve consistently in {trials} beyond baseline drift and the minimum meaningful difference.");
    }

    // Standard errors a difference must exceed. Both pairs must agree on a gain. One pair can show a regression alone
    // if it is large, or both together if it is smaller. The placebo test measures the resulting error rates.
    private const double GainErrors = 2, SingleRegressionErrors = 4, RepeatedRegressionErrors = 1.5;

    private static double Error(ProbeStatistics a, ProbeStatistics b, Func<ProbeErrors, double> select) =>
        a.Errors is { } x && b.Errors is { } y ? Math.Sqrt(select(x) * select(x) + select(y) * select(y)) : 0;

    private static Decision? CompareLatency((Phase A, Phase B)[] pairs)
    {
        foreach (bool local in new[] { false, true })
        {
            var tests = pairs.Select(p => local ? (p.A.Local, p.B.Local) : (p.A.Remote, p.B.Remote)).ToArray();
            if (tests.Any(t => t.Item1.Received < 100 || t.Item2.Received < 100)) continue; // Reported as insufficient data.
            double floor = local ? .2 : 1.0;
            if (Regressed(x => x.P95, e => e.P95, floor, .05) || Regressed(x => x.P99, e => e.P99, floor, .05) ||
                Regressed(x => x.Jitter, e => e.Jitter, floor / 2, .15))
                return new(Outcome.Regressed, $"{(local ? "Gateway" : "Reference")} latency tail or jitter deteriorated beyond the regression threshold and sampling error.");

            bool Regressed(Func<ProbeStatistics, double?> value, Func<ProbeErrors, double> error, double least, double fraction)
            {
                bool Beyond((ProbeStatistics A, ProbeStatistics B) t, double errors) => value(t.A) is double a && value(t.B) is double b &&
                    Worse(a, b, Math.Max(least, errors * Error(t.A, t.B, error)), fraction);
                return tests.Any(t => Beyond(t, SingleRegressionErrors)) || (tests.Length > 1 && tests.All(t => Beyond(t, RepeatedRegressionErrors)));
            }
        }
        return null;
    }

    // Only a session-scoped WLAN vote can use this path. No driver, QoS, FPS or loaded-latency verdict.
    internal static TweakResult WifiSession(List<TrialRun> a, List<TrialRun> b)
    {
        static TweakResult Result(Outcome outcome, string reason, double? gain = null) =>
            new(TweakKind.ScanBlocker, outcome, reason, gain, true);
        if (a.Count != 2 || b.Count != 2 || !TrialLink.Comparable(a.Concat(b)) ||
            a.Concat(b).Any(t => t.Loaded != null || !t.Idle.Wireless || t.Idle.Remote.Errors == null ||
                t.Idle.Local.Errors == null || t.Idle.Remote.Received < 285 || t.Idle.Local.Received < 285 ||
                t.Idle.Seconds < 74 || t.Idle.SentMbps > 2 || t.Idle.ReceivedMbps > 2 ||
                t.Idle.UploadMbps != 0 || t.Idle.DownloadMbps != 0))
            return Result(Outcome.Inconclusive, "The Wi-Fi connection or background traffic changed. Try again when the line is quiet.");
        var pairs = a.Zip(b).Select(p => (A:p.First.Idle, B:p.Second.Idle)).ToArray();
        if (pairs[0].B.Start < pairs[0].A.Start.AddSeconds(pairs[0].A.Seconds) ||
            pairs[1].A.Start < pairs[0].B.Start.AddSeconds(pairs[0].B.Seconds) ||
            pairs[1].B.Start < pairs[1].A.Start.AddSeconds(pairs[1].A.Seconds))
            return Result(Outcome.InsufficientData, "The measurements overlapped.");
        foreach (var (prior, next) in pairs)
            if (ComparePhase(Profile.Competitive, prior, next, false, wifiSession:true) is { } issue)
                return Result(issue.Outcome, issue.Reason);
        if (CompareLatency(pairs) is { } regression) return Result(regression.Outcome, regression.Reason);
        var drift = Math.Abs(pairs[0].A.Remote.P95!.Value - pairs[1].A.Remote.P95!.Value);
        if (!pairs.All(p => Gain(p.A.Remote.P95!.Value, p.B.Remote.P95!.Value, 1,
            Math.Max(drift, GainErrors * Error(p.A.Remote, p.B.Remote, e => e.P95)))))
            return Result(Outcome.Inconclusive, "Pausing scans did not consistently reduce slow pings.");
        double before = pairs.Average(p => p.A.Remote.P95!.Value), after = pairs.Average(p => p.B.Remote.P95!.Value);
        return Result(Outcome.Improved, $"Slow pings fell from {before:F1} to {after:F1} ms in two comparisons on a quiet connection.", before-after);
    }

    private static bool Gain(double a, double b, double floor, double noise) => a - b > Math.Max(noise, Math.Max(floor, a * .05));

    private static Decision? ComparePhase(Profile profile, Phase a, Phase b, bool loaded, bool wifiSession = false)
    {
        if (b.Errors > a.Errors || b.Discards > a.Discards)
            return new(Outcome.Regressed, "Adapter errors or discards increased.");

        foreach (var (before, after) in new[] { (a.Remote, b.Remote), (a.Local, b.Local) })
        {
            if (after.Unanswered > before.Unanswered) return new(Outcome.Regressed, "ICMP non-responses increased.");
            if (before.Received < 100 || after.Received < 100 || before.Sent != after.Sent || before.LossPercent > 2)
                return new(Outcome.InsufficientData, "At least 100 successful probes at each endpoint per phase and stable baseline replies are required.");
        }

        if (a.Machine.DpcP95 is not double dpc || b.Machine.DpcP95 is not double nextDpc || a.Machine.CpuP95 is not double cpu ||
            b.Machine.CpuP95 is not double nextCpu || a.Machine.InterruptsP95 is null || b.Machine.InterruptsP95 is null)
            return new(Outcome.InsufficientData, "Windows CPU, DPC or interrupt evidence was unavailable.");
        if (Worse(dpc, nextDpc, 2.0, .75) || (nextCpu >= 95 && nextCpu - cpu >= 5))
            return new(Outcome.Regressed, "DPC pressure increased materially or CPU scheduling headroom fell during the trial.");

        var f1 = a.Machine.Frames;
        var f2 = b.Machine.Frames;
        if (!wifiSession && (f1 is null || f2 is null || f1.SwapChain != f2.SwapChain))
            return new(Outcome.InsufficientData, "Comparable representative frame-time evidence is required for retention.");
        if (f1 != null && f2 != null && (Worse(f1.Median, f2.Median, .15, .03) || Worse(f1.P95, f2.P95, .25, .03) || Worse(f1.P99, f2.P99, .4, .04)))
            return new(Outcome.Regressed, "Representative frame times worsened.");

        if (!loaded && (Math.Abs(a.ReceivedMbps - b.ReceivedMbps) > 2 || Math.Abs(a.SentMbps - b.SentMbps) > 2))
            return new(Outcome.Inconclusive, "Competing traffic differed in the idle phases.");
        if (loaded)
        {
            if (Math.Abs(Math.Max(0, a.ReceivedMbps - a.DownloadMbps) - Math.Max(0, b.ReceivedMbps - b.DownloadMbps)) > 3 ||
                Math.Abs(Math.Max(0, a.SentMbps - a.UploadMbps) - Math.Max(0, b.SentMbps - b.UploadMbps)) > 3)
                return new(Outcome.Inconclusive, "Traffic outside the controlled transfer differed between loaded phases.");
            double minimumRatio = profile is Profile.ExtremeCompetitivePerformance or Profile.Custom ? .80 : .95;
            foreach (var (prior, next) in new[] { (a.DownloadMbps, b.DownloadMbps), (a.UploadMbps, b.UploadMbps) })
            {
                if (prior == 0 && next == 0) continue;
                if (prior < .5 || next <= 0) return new(Outcome.InsufficientData, "The controlled transfer did not sustain usable load.");
                if (next < prior * minimumRatio) return new(Outcome.Regressed, "Throughput fell beyond the selected profile's trade-off bound.");
                if (next > prior * 1.25) return new(Outcome.Inconclusive, "Offered load changed too much between phases.");
            }
            if (a.DownloadMbps == 0 && a.UploadMbps == 0) return new(Outcome.InsufficientData, "Controlled load was absent.");
        }
        return null;
    }

    private static bool Worse(double a, double b, double floor, double fraction) => b - a > Math.Max(floor, a * fraction);
}
