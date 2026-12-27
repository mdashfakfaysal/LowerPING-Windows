using LowerPING;

internal static class VerdictTests
{
    public static Task Run()
    {
        static void Expect(string message, params string[] evidence)
        {
            foreach (string part in evidence)
                if (!message.Contains(part, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Missing '{part}' in '{message}'.");
        }

        var steady = new ProbeStatistics(40, 40, 1, 2, 2, 4, 3, 4, .5) { Errors = new(.2, .3, .1) };
        var unstable = steady with { Maximum = 65, P95 = 38, P99 = 58, Jitter = 12 };
        var silent = ProbeStatistics.From(Enumerable.Repeat(new ProbeSample(DateTimeOffset.UnixEpoch, null, "TimedOut"), 40));
        var wifi = new WlanSnapshot("120000000000", "5 GHz", 161, 90, "802.11ac", 866700, 866700,
            [new("120000000001", "Neighbor", -58)]);
        Expect(Network.Diagnose(steady, ProbeStatistics.From([])), "Collecting");
        Expect(Network.Diagnose(steady, steady, true, wifi), "No problem found", "p95", "Quick test");
        Expect(Network.Diagnose(steady, steady with { Received = 38 }), "unanswered", "2/40");
        Expect(Network.Diagnose(silent, steady), "unclear", "0/40", "Tests → Adapter");
        Expect(Network.Diagnose(ProbeStatistics.From([]), steady), "unclear");
        Expect(Network.Diagnose(steady, silent), "unclear", "Settings");
        Expect(Network.Diagnose(unstable, steady, true, wifi), "unclear", "limits ping");
        Expect(Network.Diagnose(unstable, unstable), "Local link", "cable");
        Expect(Network.Diagnose(unstable, unstable, true), "Local Wi-Fi", "Ethernet");
        Expect(Network.Diagnose(unstable, unstable, true, wifi), "Local Wi-Fi", "channel 161");
        Expect(Network.Diagnose(unstable, unstable, true, wifi with { Band = "2.4 GHz", Channel = 1 }), "5 GHz");
        Expect(Network.Diagnose(unstable, unstable, true, wifi with { Signal = 35 }), "35%", "closer");
        Expect(Network.Diagnose(steady, unstable), "Upstream", "gateway", "Settings");
        Expect(Network.Diagnose(steady, steady with { Received = 30 }), "Upstream", "10/40");

        var idle = new Phase("Idle", DateTimeOffset.UnixEpoch, 10, "192.0.2.2", "192.0.2.1", Guid.NewGuid(),
            100000000, steady, steady, new(null, null, null, 0, null), 0, 0, 0, 0, 0, 0, true, []);
        var loaded = idle with { Remote = unstable, DownloadMbps = 60, ReceivedMbps = 61 };
        Expect(Network.DiagnoseLoad(idle, loaded, true), "Possible queueing", "download", "no Windows tweak", "SQM/QoS");
        Expect(Network.DiagnoseLoad(idle, loaded with { DownloadMbps = 0, UploadMbps = 8, SentMbps = 8 }, false), "upload");
        Expect(Network.DiagnoseLoad(idle, loaded with { Local = unstable }, true), "local Wi-Fi", "Ethernet");
        Expect(Network.DiagnoseLoad(idle, loaded with { Comparable = false }, false), "Inconclusive");
        Expect(Network.DiagnoseLoad(idle, loaded with { UploadMbps = 6 }, false), "Inconclusive");
        Expect(Network.DiagnoseLoad(idle, loaded with { Remote = steady }, false), "No clear queueing signal");
        Expect(Network.DiagnoseLoad(idle, loaded with { Remote = unstable with { Errors = new(25, 30, 10) } }, false), "Inconclusive");
        Network.DiagnoseLoad(idle, loaded, true, out bool actionable);
        Network.DiagnoseLoad(idle, loaded with { Remote = unstable with { Errors = new(35, 35, 1) } }, true, out bool noisy);
        if (!actionable || noisy) throw new InvalidOperationException("Only actionable signals belong on Overview.");
        return Task.CompletedTask;
    }
}
