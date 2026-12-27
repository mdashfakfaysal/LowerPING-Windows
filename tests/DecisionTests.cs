using LowerPING;

internal static class DecisionTests
{
    private const Profile Mode = Profile.ExtremeCompetitivePerformance;

    public static Task Run()
    {
        var failures = new List<string>();
        void Check(bool pass, string reason) { if (!pass) failures.Add(reason); }

        var old = Trial(0);
        var next = Trial(1);
        var idle = next with { Idle = Faster(next.Idle) };
        Decision Screen(string keyword, TrialRun b) => Decisions.Evaluate(Mode, [old, old], [b, b], keyword);
        foreach (string keyword in new[] { "*EEE", "*selectivesuspend" })
        {
            Check(Screen(keyword, idle).Outcome == Outcome.Improved, $"{keyword} missed repeated idle gain");
            Check(Screen(keyword, idle with { Loaded = null }).Outcome == Outcome.InsufficientData, "Missing load accepted");
            Check(Screen(keyword, idle with { Loaded = next.Loaded! with { Errors = 1 } }).Outcome == Outcome.Regressed, "Loaded harm ignored");
            Check(Screen(keyword, idle with { Idle = idle.Idle with { Remote = idle.Idle.Remote with { Errors = new(5, 5, 1) } } }).Outcome == Outcome.Inconclusive,
                "Idle gain did not clear the sampling error");
        }
        Check(Screen("*InterruptModeration", idle).Outcome == Outcome.Inconclusive, "Non-idle hypothesis used idle gain");

        var driver = new DriverAdapter(Guid.Empty, "NIC", "PCI", "1", "2024", "Up", "1 Gbps", true, "802.3", null);
        var rx = new DriverProperty("*ReceiveBuffers", "RX", ["512"], [], [], 64, 2048, 8);
        string[] Plan(DriverProperty property) => CandidatePlanner.Plan(new(driver, [property]), Mode, true).Select(c => c.After).ToArray();
        var choices = Plan(rx);
        Check(choices.SequenceEqual(["256", "1024"]), "Buffer alternatives were " + string.Join(", ", choices));
        var enumerated = rx with { Values = ["504", "520", "256", "1024", "512", "2048"] };
        Check(Plan(enumerated).SequenceEqual(["256", "1024"]), "Dense advertised counts missed useful alternatives");
        Check(Plan(rx with { Values = ["512", "520"] }).Length == 0, "Narrow counts should be skipped");
        Check(Plan(rx with { Keyword = "*NumRssQueues", Current = ["2"], Values = ["1", "2", "3", "4", "8"] }).SequenceEqual(["1", "4"]),
            "Queue count alternatives missed");
        var odd = rx with { Minimum = 7, Maximum = 130, Step = 10, Current = ["67"] };
        Check(Plan(odd).SequenceEqual(["37", "127"]), "Range and increment alignment failed");

        var a = new[] { Trial(0), Trial(2), Trial(4), Trial(6) };
        var b = new[] { Trial(1), Trial(3), Trial(5), Trial(7) }.Select(x => x with { Loaded = Faster(x.Loaded!) }).ToArray();
        Decision Batch(TrialRun[] before, TrialRun[] after) => Decisions.ConfirmBatch(Mode, before, after, "*InterruptModeration");
        Check(Batch(a[..2], b[..2]).Outcome == Outcome.InsufficientData, "Batch retained after screen alone");
        Check(Batch(a, b).Outcome == Outcome.Improved, "Repeated gain rejected");
        Check(Batch(a, [b[0], b[1], Trial(5), Trial(7)]).Outcome == Outcome.Inconclusive, "Unconfirmed gain retained");
        Check(Batch([a[0], a[1], a[0], a[1]], [b[0], b[1], b[0], b[1]]).Outcome != Outcome.Improved, "Reused screen retained");

        TrialRun FasterLocal(int i)
        {
            var run = Trial(i);
            return run with { Loaded = run.Loaded! with { Local = Faster(run.Loaded!).Remote } };
        }
        Check(Batch(a, [b[0], b[1], FasterLocal(5), FasterLocal(7)]).Outcome == Outcome.Inconclusive,
            "Confirmation switched endpoints");
        Check(Batch(a, [b[0], b[1], b[2], b[3] with { Loaded = b[3].Loaded! with { Discards = 1 } }]).Outcome == Outcome.Regressed,
            "Confirmation ignored a regression");

        if (failures.Count > 0) throw new InvalidOperationException(string.Join(" / ", failures));
        Console.WriteLine("Idle, numeric alternatives and batch confirmation checks passed.");
        return Task.CompletedTask;
    }

    private static Phase Faster(Phase phase) => phase with { Remote = phase.Remote with { P95 = 14, P99 = 18 } };

    private static TrialRun Trial(int i)
    {
        var start = DateTimeOffset.UnixEpoch.AddMinutes(i * 2);
        var stats = new ProbeStatistics(160, 160, 8, 10, 11, 30, 20, 24, .5) { Errors = new(.5, .5, .1) };
        var phase = new Phase("Trial", start, 32, "1.1.1.1", "192.0.2.1", Guid.Empty, 1_000_000_000, stats, stats,
            new(35, .5, 50_000, 30, new(3500, "0xa", 5.5, 9, 12)), 0, 0, 0, 0, 0, 0, true, []);
        return new(phase, phase with { Start = start.AddMinutes(1), UploadMbps = 90, SentMbps = 90 });
    }
}
