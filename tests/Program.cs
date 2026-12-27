using System.Diagnostics;
using System.Net;
using LowerPING;

if (args is ["--wifi-readback", var adapter] && Guid.TryParse(adapter,out var readId))
    return await WifiRollbackLab.Run(readId,false);
if (args is ["--wifi-rollback", var device, "--apply-and-restore"] && Guid.TryParse(device,out var writeId))
    return await WifiRollbackLab.Run(writeId,true);
if (args is ["--diagnose"]) { await Diagnostics.Run(); return 0; }
if (args is ["--monitor-cpu"]) { await MonitorBench.Run(); return 0; }
if (args is ["--tweak-fakes"]) { await TweakTests.Protocol(); await TweakTests.Trials(); await TweakTests.Recovery(); return 0; }

var tests = new (string Name, Func<Task> Run)[]
{
    ("Server comparison limits and cancellation", async () =>
    {
        var ip=IPAddress.Parse("192.0.2.1");
        foreach(var invalid in new IPAddress[][]{[ip],[ip,ip],[ip,IPAddress.Any]})
        {
            try { await ServerComparison.Run(invalid,null,default); }
            catch(ArgumentException) { continue; }
            throw new Exception("Invalid address set was accepted.");
        }
        try { await ServerComparison.Run([ip,IPAddress.Parse("192.0.2.2")],null,new CancellationToken(true)); }
        catch(OperationCanceledException) { return; }
        throw new Exception("Cancelled ping run was accepted.");
    }),
    ("Automatic Wi-Fi evidence, exclusions, cancellation and restore", TweakTests.AutomaticWifi),
    ("Boost worker, evidence binding, restore and disconnect", TweakTests.Protocol),
    ("Boost cancellation, game detection, driver refusal and trial evidence", TweakTests.Trials),
    ("Boost write-ahead, crash recovery, conflicting and legacy policies", TweakTests.Recovery),
    ("Wi-Fi association, rate bounds and rollback", WifiTrialsTests.Run),
    ("PresentMon capture selection and automatic PID", FrameInputTests.Run),
    ("Overview verdicts and directional diagnosis", VerdictTests.Run),
    ("reject corrupt or oversized recovery state and defer to an active writer", RecoveryTests.Run),
    ("native WLAN connection, cached results and notifications", WlanTests.Run),
    ("warm-up, progressive uploads, budget and directional comparisons", LoadTests.Run),
    ("idle hypotheses, count spacing and independent confirmation", DecisionTests.Run),
    ("statistics, jitter and unanswered observations", Statistics),
    ("driver flags, ranges and eligibility", Capabilities),
    ("latency-first decision with controlled throughput reduction", LatencyFirst),
    ("loss, jitter and frame/DPC regression", Regressions),
    ("insufficient evidence and baseline drift", Inconclusive),
    ("placebo, benefit and harm error rates", ErrorRates),
    ("write-ahead, exclusivity and readback-verified rollback", Rollback),
    ("baseline edits belong to the external writer", ExternalChange),
    ("reporting failure cannot interrupt cleanup", FailedProgress),
    ("interruption, failed rollback and subsequent recovery", CrashRecovery),
    ("unchanged driver identity required on recovery", StaleDriver),
    ("retained change restores exactly", RestoreRetained),
    ("batch requires a fresh run and restores a screen-only winner", BatchConfirmation),
    ("declined candidate leaves settings alone", Unsupported),
    ("PresentMon QPC and minimum coverage", FrameTimes),
    ("unsafe path and load parameter rejection", Validation),
    ("Windows adapter inventory and actual driver parsing", Inventory),
    ("Windows route lookup and real ICMP probe", RouteAndProbe),
    ("live path reuse and game detection", LivePath),
    ("Windows host accounting and baseline counters", BenchmarkWindows)
};
if (args is ["--live-load"] or ["--live-load", _])
{
    int budget = args.Length == 1 ? 32 : int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
    tests = [.. tests, ($"explicit HTTPS load and payload accounting ({budget} MiB)", () => LiveLoad(budget))];
}
else if (args.Length > 0) throw new ArgumentException("Use --diagnose, --monitor-cpu or --live-load [MiB].");
int failures = 0;
foreach (var (name, run) in tests)
{
    try { await run(); Console.WriteLine("PASS  " + name); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL  {name}: {ex}"); failures++; }
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} groups passed");
return failures == 0 ? 0 : 1;

static void Check(bool value, string reason = "Assertion failed") { if (!value) throw new InvalidOperationException(reason); }
static async Task Throws<T>(Func<Task> function) where T : Exception
{
    try { await function(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

static Task Statistics()
{
    DateTimeOffset now = DateTimeOffset.UnixEpoch;
    var result = ProbeStatistics.From(new[] { new ProbeSample(now, 10, "Success"), new(now, 12, "Success"), new(now, null, "TimedOut"), new(now, 18, "Success") });
    Check(result is { Sent: 4, Received: 3, Unanswered: 1, Minimum: 10, Median: 12, Maximum: 18, Jitter: 2, LossPercent: 25 });
    Check(Math.Abs(result.P95!.Value - 17.4) < .0001);
    Check(ProbeStatistics.From([]).P99 is null);
    return Task.CompletedTask;
}

static Task Capabilities()
{
    var driver = Fake.Adapter();
    var ranges = new DriverProperty("*ReceiveBuffers", "RX buffers", ["256"], [], [], 64, 512, 8);
    var caps = new DriverState(driver, [Fake.Property("1"), ranges, new("*JumboPacket", "Jumbo", ["1500"], ["1500", "9000"], [], null, null, null)]);
    Check(ranges.Permits("264") && !ranges.Permits("263") && !ranges.Permits("520"));
    Check(CandidatePlanner.Plan(caps, Profile.Balanced, true).Length == 0);
    Check(CandidatePlanner.Plan(caps, Profile.Competitive, true).Select(x => x.Keyword).SequenceEqual(["*InterruptModeration"]));
    Check(!CandidatePlanner.Plan(caps, Profile.ExtremeCompetitivePerformance, false).Any(p => p.Keyword == ranges.Keyword));
    Check(CandidatePlanner.Plan(caps, Profile.ExtremeCompetitivePerformance, true).Any(p => p.Keyword == ranges.Keyword));
    Check(CandidatePlanner.Plan(caps with { Adapter = driver with { HardwareInterface = false } }, Profile.Custom, true).Length == 0);
    Check(!CandidatePlanner.IsAllowed("ArbitraryProperty"));
    return Task.CompletedTask;
}

static Task LatencyFirst()
{
    var old = Trial(24, 28, 95); var next = Trial(18, 22, 80);
    Check(Decisions.Evaluate(Profile.ExtremeCompetitivePerformance, [old, old], [next, next]).Outcome == Outcome.Improved);
    Check(Decisions.Evaluate(Profile.Competitive, [old, old], [next, next]).Outcome == Outcome.Regressed);
    Check(Decisions.Evaluate(Profile.ExtremeCompetitivePerformance, [old, old], [next with { Loaded = next.Loaded! with { UploadMbps = 60, SentMbps = 60 } }, next]).Outcome == Outcome.Regressed);
    Check(Decisions.Evaluate(Profile.ExtremeCompetitivePerformance, [old, old], [next with { Loaded = next.Loaded! with { SentMbps = 100 } }, next]).Outcome == Outcome.Inconclusive);
    return Task.CompletedTask;
}

static Task Regressions()
{
    var old = Trial(24, 28); var next = Trial(18, 22);
    var phase = next.Loaded!;
    foreach (var bad in new[]
    {
        phase with { Remote = phase.Remote with { Received = 159 } },
        phase with { Remote = phase.Remote with { Jitter = 3 } },
        phase with { Errors = 1 },
        phase with { Discards = 1 },
        phase with { Machine = phase.Machine with { DpcP95 = 15 } },
        phase with { Machine = phase.Machine with { Frames = phase.Machine.Frames! with { P99 = 25 } } },
        phase with { Machine = phase.Machine with { Frames = phase.Machine.Frames! with { Median = 6 } } },
        phase with { Remote = phase.Remote with { P99 = 32 } }
    }) Check(Decisions.Evaluate(Profile.ExtremeCompetitivePerformance, [old, old], [next with { Loaded = bad }, next]).Outcome == Outcome.Regressed);
    return Task.CompletedTask;
}

static Task Inconclusive()
{
    var old = Trial(24, 28); var next = Trial(18, 22);
    Check(Decisions.Evaluate(Profile.ExtremeCompetitivePerformance, [old, Trial(34, 38)], [next, next]).Outcome == Outcome.Inconclusive);
    var absent = next with { Idle = next.Idle with { Machine = next.Idle.Machine with { Frames = null } } };
    Check(Decisions.Evaluate(Profile.ExtremeCompetitivePerformance, [old, old], [absent, absent]).Outcome == Outcome.InsufficientData);
    Check(Decisions.Evaluate(Profile.ExtremeCompetitivePerformance, [old, old], [next with { Loaded = null }, next]).Outcome == Outcome.InsufficientData);
    Check(Decisions.Evaluate(Profile.ExtremeCompetitivePerformance, [old, old], [next with { Loaded = next.Loaded! with { Comparable = false } }, next]).Outcome == Outcome.Inconclusive);
    return Task.CompletedTask;
}

static Task ErrorRates()
{
    // Simulated loaded phases with persistent queueing. Seeds are fixed, so the rates are repeatable.
    var (kept, blamed) = Rates(1);
    Check(kept <= 4 && blamed <= 30, $"Placebo: {kept}/200 kept, {blamed}/200 called a regression.");
    var (helped, _) = Rates(.4);
    Check(helped >= 160, $"Large benefit: {helped}/200 detected.");
    var (harmful, caught) = Rates(1.6);
    Check(harmful == 0 && caught >= 160, $"Harm: {harmful}/200 kept, {caught}/200 detected.");
    Console.WriteLine($"      Of 200 trials each: placebo kept {kept}, placebo blamed {blamed}, benefit found {helped}, harm caught {caught}.");
    return Task.CompletedTask;

    static (int Improved, int Regressed) Rates(double effect)
    {
        int improved = 0, regressed = 0;
        Parallel.For(0, 200, seed =>
        {
            var random = new Random(seed);
            TrialRun Run(double scale)
            {
                var shape = Trial(24, 28);
                return new(shape.Idle with { Remote = Rtt(20, .8, .1, 1), Local = Rtt(.4, .1, .4, 1) },
                    shape.Loaded! with { Remote = Rtt(20, 18, .7, scale), Local = Rtt(.4, 1.5, .6, scale) });
            }
            ProbeStatistics Rtt(double propagation, double queue, double spread, double scale)
            {
                double level = Normal();
                return ProbeStatistics.WithErrors(Enumerable.Range(0, 160).Select(_ =>
                {
                    level = .7 * level + Math.Sqrt(1 - .49) * Normal();
                    return new ProbeSample(DateTimeOffset.UnixEpoch, propagation + scale * queue * Math.Exp(spread * level), "Success");
                }));
            }
            double Normal() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
            TrialRun a1 = Run(1), b1 = Run(effect), a2 = Run(1), b2 = Run(effect);
            var outcome = Decisions.Evaluate(Profile.ExtremeCompetitivePerformance, [a1, a2], [b1, b2]).Outcome;
            if (outcome == Outcome.Improved) Interlocked.Increment(ref improved);
            if (outcome == Outcome.Regressed) Interlocked.Increment(ref regressed);
        });
        return (improved, regressed);
    }
}

static async Task Rollback()
{
    using var temp = new Temp();
    using var journal = new Journal(temp.Root);
    await Throws<IOException>(() => Task.Run(() => { using var other = new Journal(temp.Root); }));
    var fake = new Fake { BeforeSet = () => Check(journal.State.Pending is not null && File.Exists(Path.Combine(temp.Root, "transactions.json"))) };
    var mode = Profile.ExtremeCompetitivePerformance;
    var result = await new Experiments(journal, fake).RunAsync(fake.Change, mode, true,
        (_, _) => Task.FromResult(fake.Value == "0" ? Trial(35, 40) : Trial(24, 28)), _ => Task.CompletedTask, _ => { }, CancellationToken.None);
    Check(result is { Decision.Outcome: Outcome.Regressed, Retained: false } && fake.Value == "1" && journal.State.Pending is null);
    Check(fake.Writes.SequenceEqual(["0", "1", "0", "1"]));
}

static async Task ExternalChange()
{
    using (var temp = new Temp())
    using (var journal = new Journal(temp.Root))
    {
        var device = new Fake();
        var stopped = await new Experiments(journal, device).RunAsync(device.Change, Profile.ExtremeCompetitivePerformance, true,
            (_, _) => Task.FromResult(Trial(24, 28)), _ => Task.CompletedTask, _ => { }, CancellationToken.None,
            beforeApply: () => throw new InvalidOperationException("Service stopped."));
        Check(stopped.Decision.Outcome == Outcome.Failed && device.Writes.Count == 0 && journal.State.Pending is null);
    }
    foreach (int baseline in new[] { 1, 2 })
    {
        using var temp = new Temp();
        using var journal = new Journal(temp.Root);
        var fake = new Fake();
        int runs = 0;
        var report = await new Experiments(journal, fake).RunAsync(fake.Change, Profile.ExtremeCompetitivePerformance, true,
            (name, _) =>
            {
                if (name.StartsWith("A") && ++runs == baseline) fake.Value = "0";
                return Task.FromResult(Trial(24, 28));
            }, _ => Task.CompletedTask, _ => { }, CancellationToken.None);
        Check(!report.Retained && fake.Value == "0" && fake.Writes.Count == 2 * (baseline - 1) && journal.State.Pending is null,
            $"External edit during A{baseline} overwritten. Writes: {string.Join(", ", fake.Writes)}");
    }
}

static async Task FailedProgress()
{
    using var temp = new Temp();
    using var journal = new Journal(temp.Root);
    var fake = new Fake();
    var report = await new Experiments(journal, fake).RunAsync(fake.Change, Profile.ExtremeCompetitivePerformance, true,
        (_, _) => Task.FromResult(Trial(24, 28)), _ => Task.CompletedTask,
        _ => { if (fake.Value == "0") throw new IOException("Lost client."); }, CancellationToken.None);
    Check(report.Decision.Outcome == Outcome.Failed && !report.Retained && fake.Value == "1" && journal.State.Pending is null);
}

static async Task CrashRecovery()
{
    using var temp = new Temp();
    var fake = new Fake();
    using (var journal = new Journal(temp.Root))
    {
        using var stop = new CancellationTokenSource();
        var result = await new Experiments(journal, fake).RunAsync(fake.Change, Profile.ExtremeCompetitivePerformance, true,
            (_, _) =>
            {
                if (fake.Value == "0") { fake.FailRestore = true; stop.Cancel(); stop.Token.ThrowIfCancellationRequested(); }
                return Task.FromResult(Trial(24, 28));
            }, _ => Task.CompletedTask, _ => { }, stop.Token);
        Check(result.Decision.Outcome == Outcome.Cancelled && result.RecoveryPending && result.Recovery.StartsWith("Recovery is still pending", StringComparison.Ordinal) && fake.Value == "0");
    }
    using var reopened = new Journal(temp.Root);
    Check(reopened.State.Pending?.Change == fake.Change);
    fake.FailRestore = false;
    Check(await new Experiments(reopened, fake).RecoverPendingAsync(CancellationToken.None));
    Check(fake.Value == "1" && reopened.State.Pending is null);
}

static async Task StaleDriver()
{
    using var temp = new Temp();
    using var journal = new Journal(temp.Root);
    var fake = new Fake { Value = "0", Driver = Fake.Adapter() with { DriverVersion = "changed" } };
    journal.Write(journal.State with { Pending = new(Guid.NewGuid(), DateTimeOffset.UtcNow, "test", fake.Change) });
    await Throws<InvalidOperationException>(async () => await new Experiments(journal, fake).RecoverPendingAsync(CancellationToken.None));
    Check(fake.Writes.Count == 0 && journal.State.Pending is not null);
}

static async Task BatchConfirmation()
{
    foreach (bool repeated in new[] { false, true })
    {
        using var temp = new Temp();
        using var journal = new Journal(temp.Root);
        var fake = new Fake { BeforeSet = () => Check(journal.State.Pending is not null) };
        int runs = 0;
        var result = await new Experiments(journal, fake).RunAsync(fake.Change, Profile.ExtremeCompetitivePerformance, true,
            (_, _) =>
            {
                var start = DateTimeOffset.UnixEpoch.AddMinutes(2 * runs++);
                var trial = fake.Value == "0" && (runs <= 4 || repeated) ? Trial(18, 22) : Trial(24, 28);
                return Task.FromResult(new TrialRun(trial.Idle with { Start = start }, trial.Loaded! with { Start = start.AddMinutes(1) }));
            }, _ => Task.CompletedTask, _ => { }, CancellationToken.None, batch: true);
        Check(runs == 8 && result.Retained == repeated, $"After {runs} runs, retained = {result.Retained}. {result.Decision.Reason}");
        Check(journal.State.Pending is null && journal.State.Retained.Length == (repeated ? 1 : 0));
        Check(fake.Value == (repeated ? "0" : "1"));
    }
}

static async Task RestoreRetained()
{
    using var temp = new Temp();
    using var journal = new Journal(temp.Root);
    var fake = new Fake();
    var lab = new Experiments(journal, fake);
    var retained = await lab.RunAsync(fake.Change, Profile.ExtremeCompetitivePerformance, true,
        (_, _) => Task.FromResult(fake.Value == "0" ? Trial(18, 22) : Trial(24, 28)), _ => Task.CompletedTask, _ => { }, CancellationToken.None);
    Check(retained.Retained && fake.Value == "0" && journal.State.Retained.Length == 1);
    Check(!await TemporaryRecovery.RestoreAsync(journal, default));
    Check(!await lab.RecoverPendingAsync(default));
    Check(fake.Value == "0" && journal.State.Retained.Length == 1, "Pending-only repair must preserve saved choices.");
    Check(await lab.RestoreLatestAsync(CancellationToken.None));
    Check(fake.Value == "1" && journal.State.Pending is null && journal.State.Retained.Length == 0);
}

static async Task Unsupported()
{
    using var temp = new Temp();
    using var journal = new Journal(temp.Root);
    var fake = new Fake();
    await Throws<InvalidOperationException>(async () => await new Experiments(journal, fake).RunAsync(fake.Change with { Applied = "999" },
        Profile.ExtremeCompetitivePerformance, true, (_, _) => throw new InvalidOperationException("Must fail validation first"),
        _ => Task.CompletedTask, _ => { }, CancellationToken.None));
    Check(fake.Writes.Count == 0 && journal.State == JournalState.Empty);
}

static async Task FrameTimes()
{
    using var temp = new Temp();
    string path = Path.Combine(temp.Root, "frames.csv");
    long start = Stopwatch.GetTimestamp();
    using (var output = File.CreateText(path))
    {
        await output.WriteLineAsync("Application,ProcessID,SwapChainAddress,QPCTime,MsBetweenPresents");
        for (int i = 0; i <= 400; i++) await output.WriteLineAsync($"Example.exe,150,0x1,{start + i * 100},8.5");
    }
    var frames = await FrameCapture.ReadAsync(new(path, 150), start, start + 40_000, CancellationToken.None);
    Check(frames is { Count: 401, Median: 8.5, P95: 8.5, P99: 8.5 });
    Check(await FrameCapture.ReadAsync(new(path, 151), start, start + 40_000, CancellationToken.None) is null);
    Check(await FrameCapture.ReadAsync(new(path, 150), start, start + 80_000, CancellationToken.None) is null);
    using (var output = File.CreateText(path))
    {
        await output.WriteLineAsync("Application,ProcessID,SwapChainAddress,CPUStartQPC");
        long tickStep = Stopwatch.Frequency / 100;
        for (int i = 0; i <= 400; i++) await output.WriteLineAsync($"Example.exe,150,0x1,{start + i * tickStep}");
    }
    Check(await FrameCapture.ReadAsync(new(path, 150), start, start + 4 * Stopwatch.Frequency, CancellationToken.None) is { Count: 400, Median: 10 });
}

static async Task Validation()
{
    Check(!LocalPath.IsSafeFile(@"\\localhost\share\x.csv", ".csv", 1024));
    Check(!LocalPath.IsSafeFile(@"C:\temp\x.csv:stream", ".csv", 1024));
    Check(!Network.IsProbeTarget(IPAddress.Loopback) && !Network.IsProbeTarget(IPAddress.Parse("224.0.0.1")));
    await Throws<ArgumentException>(() => Task.Run(() => new LoadPlan(new("http://example.com/"), null, 16).Validate()));
    await Throws<ArgumentException>(() => Task.Run(() => new LoadPlan(new("https://user:pass@example.com/"), null, 16).Validate()));
    await Throws<ArgumentException>(() => Task.Run(() => new LoadPlan(new("https://example.com/"), null, int.MaxValue).Validate()));
    using var temp = new Temp();
    File.WriteAllText(Path.Combine(temp.Root, "transactions.json"), "{\"Schema\":-1,\"Pending\":null,\"Retained\":[]}");
    await Throws<IOException>(() => Task.Run(() => { using var journal = new Journal(temp.Root); }));
}

static async Task Inventory()
{
    Check(Network.Discover().Length > 0);
    var drivers = await WindowsSettings.AdaptersAsync(CancellationToken.None);
    Check(drivers.Length > 0 && drivers.Any(d => d.Id != Guid.Empty && d.Status == "Up"));
    var selected = drivers.FirstOrDefault(x => x.Status == "Up" && x.HardwareInterface) ?? drivers.First(x => x.Status == "Up");
    var details = await WindowsSettings.InspectAsync(selected.Id, CancellationToken.None);
    Check(details.Adapter.Id == selected.Id);
    var stack = await WindowsSettings.StackAsync(CancellationToken.None);
    Check(stack.Contains("DEFAULT ROUTES", StringComparison.Ordinal) && stack.Contains("TCP TEMPLATES", StringComparison.Ordinal));
    Check(details.Properties.All(p => p.Current is not null && p.Values is not null && p.Labels is not null));
    var dns = await WindowsSettings.CompareDnsAsync("example.com", null, CancellationToken.None);
    Check(dns.Contains("Windows DNS configuration", StringComparison.Ordinal) && dns.Contains("Local cache only", StringComparison.Ordinal));
    Console.WriteLine($"      Windows returned {drivers.Length} interfaces and {details.Properties.Length} visible properties for {selected.Name}.");
}

static async Task RouteAndProbe()
{
    var ipv4 = IPAddress.Parse("1.1.1.1");
    var route = Network.Path(ipv4);
    Check(route is not null && Network.BestInterface(ipv4) == route.Adapter.Index);
    Check(IPAddress.TryParse(route!.Source, out _), "Windows did not return the chosen source address.");
    using var probe = new Probe();
    var reply = await probe.SendAsync(IPAddress.Loopback, CancellationToken.None);
    Check(reply is { Status: "Success", Milliseconds: > 0 });
}

static Task LivePath()
{
    var target = IPAddress.Parse("1.1.1.1");
    var reader = new PathReader(target);
    Check(reader.Read() is not null, "IPv4 reference lacks a route.");
    var reused = reader.Read()!;
    var full = Network.Path(target)!;
    static Adapter Fixed(Adapter a) => a with { Received = 0, Sent = 0, Errors = 0, Discards = 0 };
    Check(reused with { Adapter = Fixed(reused.Adapter) } == full with { Adapter = Fixed(full.Adapter) }, "The reused reading differs from a full one.");
    Check(reused.Adapter.Received > 0 && full.Adapter.Received >= reused.Adapter.Received, "Reused counters are not live.");
    reader.Invalidate();
    Check(reader.Read() is not null);
    // This test process stands in for a custom game. The same name at another path must not match.
    var self = Environment.ProcessPath!;
    if (Protection.RunningGame(null) is null)
    {
        Check(Protection.RunningGame(self) == Path.GetFileNameWithoutExtension(self));
        Check(Protection.RunningGame(Path.Combine(@"C:\elsewhere", Path.GetFileName(self))) is null);
    }
    return Task.CompletedTask;
}

static async Task BenchmarkWindows()
{
    var path = Network.Path(IPAddress.Parse("1.1.1.1")) ?? throw new InvalidOperationException("IPv4 reference lacks a route.");
    // P95 requires five valid one-second samples. Leave room for coalesced timer ticks on busy runners.
    var measured = await Benchmark.MeasureAsync("Windows integration", path, 14, 1000, null, null, CancellationToken.None);
    Check(measured.Remote.Sent == 14 && measured.Seconds >= 5 && measured.ReceivedMbps >= 0 && measured.SentMbps >= 0);
    Check(measured.Machine.Intervals >= 5 && measured.Machine.CpuP95 is not null && measured.Machine.DpcP95 is not null && measured.Machine.InterruptsP95 is not null,
        $"Incomplete host counters after {measured.Seconds:F1}s: {measured.Machine}");
    Console.WriteLine($"      Reference {measured.Remote.Received}/{measured.Remote.Sent}, gateway {measured.Local.Received}/{measured.Local.Sent}, CPU/DPC/interrupt samples {measured.Machine.Intervals}.");
}

static async Task LiveLoad(int budget)
{
    Check(Protection.RunningGame(null) is null, "A known game is running. Skipping demand generation.");
    var path = Network.Path(IPAddress.Parse("1.1.1.1")) ?? throw new InvalidOperationException("IPv4 reference lacks a route.");
    var load = new LoadPlan(new("https://speed.cloudflare.com/__down?bytes=1000000"), new("https://speed.cloudflare.com/__up"), budget);
    var measured = await Benchmark.MeasureAsync("Explicit integration load", path, 6, 250, load, null, CancellationToken.None);
    Check(measured.Comparable && measured.DownloadMbps > 0 && measured.UploadMbps > 0 && measured.Remote.Sent == 6, string.Join(" ", measured.Notes));
    Console.WriteLine($"      HTTPS down {measured.DownloadMbps:F2} Mbps, up {measured.UploadMbps:F2} Mbps. {string.Join(" ", measured.Notes)}");
}

static TrialRun Trial(double p95, double p99, double throughput = 90)
{
    var remote = new ProbeStatistics(160, 160, 5, 8, 10, p99 + 5, p95, p99, .5);
    var local = new ProbeStatistics(160, 160, .2, .3, .3, 1, .5, .9, .05);
    var phase = new Phase("Trial", DateTimeOffset.UnixEpoch, 32, "1.1.1.1", "192.0.2.1", Fake.Id, 1_000_000_000, remote, local,
        new(35, .5, 50_000, 30, new(3500, "0xa", 5.5, 9, 12)), 0, 0, 0, 0, 0, 0, true, []);
    return new(phase with { Remote = remote with { P95 = 10, P99 = 12 } }, phase with { UploadMbps = throughput, SentMbps = throughput });
}

sealed class Fake : IAdapterControl
{
    public static Guid Id { get; } = Guid.Parse("6e9339ba-33a7-4512-9678-5fedf006d833");
    public static DriverAdapter Adapter() => new(Id, "Test NIC", "PCI\\Test", "1.0", "2024-01-01", "Up", "1 Gbps", true, "802.3", "True");
    public static DriverProperty Property(string value) => new("*InterruptModeration", "Interrupt moderation", [value], ["0", "1"], ["Disabled", "Enabled"], null, null, null);
    public DriverAdapter Driver { get; init; } = Adapter();
    public Change Change => new(Adapter(), "*InterruptModeration", "1", "0");
    public string Value { get; set; } = "1";
    public bool FailRestore { get; set; }
    public List<string> Writes { get; } = [];
    public Action? BeforeSet { get; init; }
    public Task<DriverState> Inspect(Guid id, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(new DriverState(Driver, [Property(Value)])); }
    public Task Set(DriverAdapter adapter, string keyword, string expected, string value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        BeforeSet?.Invoke();
        if (Value != expected || (value == "1" && FailRestore)) throw new IOException("Simulated driver failure.");
        Writes.Add(value); Value = value; return Task.CompletedTask;
    }
}

sealed class Temp : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("LowerPING-test-").FullName;
    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(Root)) File.Delete(file);
        Directory.Delete(Root);
    }
}
