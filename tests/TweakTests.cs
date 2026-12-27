using System.ComponentModel;
using System.IO.Pipes;
using System.Text.Json;
using LowerPING;

internal static class TweakTests
{
    private const TweakKind Lane = TweakKind.GameLane, Scan = TweakKind.ScanBlocker;
    private static readonly LaneCalibration Calibration = new(Environment.OSVersion.Version.ToString(), 8, 0, 7, true);
    private static TweakPlan Plan(params TweakKind[] kinds) => new(new(kinds, "192.0.2.4", @"C:\game.exe", 10_000_000),
        new(null, new Uri("https://upload.invalid/"), 256), new(@"C:\frames.csv", 123));
    private static void Check(bool ok, string what = "Unexpected tweak state")
    {
        if (!ok) throw new InvalidOperationException(what);
    }

    private static async Task Refuses(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or AggregateException or OperationCanceledException or NotSupportedException) { return; }
        throw new InvalidOperationException("Operation was not refused.");
    }

    private sealed class Progress : IProgress<TweakProgress>
    {
        internal int Count;
        public void Report(TweakProgress value) { Count++; }
    }

    internal static async Task Protocol()
    {
        var plan = Plan(Lane, Scan);
        var current = plan.Request;
        var progress = new Progress();
        await using (var declined = new TweakEngine(() => current, (_, _) => throw new Win32Exception(1223), () => []))
        {
            Check((await declined.TryAsync(current, progress, default)).All(r => r is { Restored: true, Outcome: Outcome.Cancelled }));
            await Refuses(() => declined.KeepAsync([Lane], default));
        }

        foreach (var scenario in new[] { "restore", "scope", "target", "game", "exit", "route", "lost pipe", "cancel", "exit during trial" })
        {
            Console.WriteLine("      Boost pipe scenario " + scenario);
            using var dir = new Temp();
            var fake = new Device();
            current = plan.Request;
            Task? worker = null;
            NamedPipeServerStream? ui = null;
            using var stop = new CancellationTokenSource();
            async Task<Stream> Connect(BoostRequest request, CancellationToken ct)
            {
                string name = "LowerPING-test-" + Guid.NewGuid().ToString("N");
                ui = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                var ready = ui.WaitForConnectionAsync(ct);
                await client.ConnectAsync(3000, ct);
                await ready;
                worker = Task.Run(Run);
                return ui;
                async Task Run()
                {
                    using (client)
                    using (var journal = new Journal(dir.Root))
                    {
                        try { await TweakWorker.ServeAsync(client, new(journal, fake, fake, plan, Calibration), default); }
                        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException) { }
                    }
                }
            }

            await using var engine = new TweakEngine(() => current, Connect, () => []);
            if (scenario == "exit during trial")
            {
                fake.PauseCandidate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var trial = engine.TryAsync(current, progress, default);
                await fake.PauseCandidate.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Check(fake.Installed.Count == 2);
                await engine.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
                await Refuses(() => trial);
            }
            else if (scenario == "cancel")
            {
                fake.AfterWrite = stop.Cancel;
                await Refuses(() => engine.TryAsync(current, progress, stop.Token));
            }
            else
            {
                progress.Count = 0;
                var results = await engine.TryAsync(current, progress, default);
                Check(results.Count == 2 && results.All(r => r is { Outcome: Outcome.Improved, Restored: true, GainMs: 10 }) &&
                    progress.Count == 8 && fake.Clean, "Expected two restored winners.");
                if (scenario == "target") current = current with { Target = "192.0.2.9" };
                if (scenario == "game") current = current with { GameExecutable = @"C:\new.exe" };
                if (scenario == "scope") fake.Current = fake.Current with { Adapter = Guid.NewGuid() };
                if (scenario is "scope" or "target" or "game") await Refuses(() => engine.KeepAsync([Lane, Scan], default));
                else
                {
                    await engine.KeepAsync([Lane, Scan], default);
                    Check((await engine.StatusAsync(default)).All(s => s.Phase == TweakPhase.On));
                    Check(fake.Installed.Count == 2 && fake.Streaming && !fake.Background);
                    if (scenario == "route") fake.Current = fake.Current with { Gateway = "192.0.2.99" };
                    if (scenario == "lost pipe") ui!.Dispose();
                    if (scenario == "exit") await engine.DisposeAsync();
                    if (scenario == "restore")
                    {
                        await engine.RestoreAsync([Lane], default);
                        Check(fake.Installed.Count == 0 && fake.Streaming);
                        await engine.RestoreAsync([Scan], default);
                        Check((await engine.StatusAsync(default)).Count==0,"A closed verified session must consult current adapter availability.");
                        await Refuses(() => engine.KeepAsync([Scan], default));
                    }
                }
            }
            await worker!.WaitAsync(TimeSpan.FromSeconds(20));
            Check(fake.Clean, scenario + " left a change.");
            using var reopened = new Journal(dir.Root);
            Check(!reopened.State.HasTemporary && reopened.State.Schema == 1);
            if (scenario is "lost pipe" or "route") await engine.StatusAsync(default);
        }
    }

    internal static async Task AutomaticWifi()
    {
        var plan = new TweakPlan(new BoostRequest([Scan], "192.0.2.4", null, 0) { AutomaticWifi = true }, null, null);
        foreach (string issue in new[]{"win","flat","worse","drift","loss","no scans","busy","short","game","no counters","route","candidate scans","cancel"})
        {
            using var dir = new Temp();
            using var journal = new Journal(dir.Root);
            using var stop = new CancellationTokenSource();
            var fake = new Device { Issue = issue, Automatic = true };
            fake.OnMeasure = count =>
            {
                if (count != 2) return;
                if (issue == "game") fake.Game = true;
                if (issue == "route") fake.Current = fake.Current with { Source = "192.0.2.7" };
                if (issue == "cancel") stop.Cancel();
            };
            var session = new TweakSession(journal, fake, fake, plan, null);
            var result = (await session.TryAsync(_ => {},stop.Token)).Single();
            Check(fake.Clean && result.Restored && !journal.State.HasTemporary, issue);
            if (issue == "win")
            {
                Check(result.Outcome == Outcome.Improved && result.GainMs == 10, result.Reason);
                await session.KeepAsync([Scan], default);
                Check(session.Active && journal.State.Scan != null && !fake.Background && fake.Streaming);
                await session.EndAsync();
                Check(fake.Clean && !journal.State.HasTemporary);
            }
            else
            {
                Check(result.Outcome != Outcome.Improved, issue);
                await Refuses(() => session.KeepAsync([Scan], default));
            }
        }
        foreach (var bad in new[]{plan with { Upload = Plan(Scan).Upload }, plan with { Frames = Plan(Scan).Frames },
            plan with { Request = plan.Request with { Tweaks = [Lane] } }})
        {
            using var dir = new Temp();
            using var journal = new Journal(dir.Root);
            var fake = new Device();
            try { await new TweakSession(journal, fake, fake, bad, null).TryAsync(_ => {},default); }
            catch (ArgumentException) { Check(fake.Clean && !journal.State.HasTemporary); continue; }
            throw new InvalidOperationException("Mixed automatic mode was not rejected.");
        }
    }

    internal static async Task Trials()
    {
        foreach (var kind in new[] { Lane, Scan })
        {
            // Interrupt before and after every measurement, and after each individual write in both pairs and Keep.
            foreach (var step in Enumerable.Range(1, 4))
            foreach (bool before in new[] { true, false })
            {
                using var temp = new Temp();
                using var journal = new Journal(temp.Root);
                using var stop = new CancellationTokenSource();
                var fake = new Device { OnMeasure = count => { if (!before && count == step) stop.Cancel(); } };
                var session = new TweakSession(journal, fake, fake, Plan(kind), Calibration);
                var result = await session.TryAsync(p => { if (before && p.Step == step) stop.Cancel(); }, stop.Token);
                Check(result.Single() is { Outcome: Outcome.Cancelled, Restored: true } && fake.Clean && !journal.State.HasTemporary);
                await Refuses(() => session.KeepAsync([kind], default));
            }
            foreach (var step in Enumerable.Range(1, 6))
            {
                using var temp = new Temp();
                using var journal = new Journal(temp.Root);
                using var stop = new CancellationTokenSource();
                int writes = 0;
                var fake = new Device { AfterWrite = () => { if (++writes == step) stop.Cancel(); } };
                var session = new TweakSession(journal, fake, fake, Plan(kind), Calibration);
                var result = await session.TryAsync(_ => { }, stop.Token);
                if (step <= 4) Check(result.Single().Outcome == Outcome.Cancelled);
                else await Refuses(() => session.KeepAsync([kind], stop.Token));
                Check(stop.IsCancellationRequested && fake.Clean && !journal.State.HasTemporary);
            }
        }

        foreach (string issue in new[] { "ignored", "lost", "game", "ethernet", "short", "no scans", "busy", "frames",
            "load", "drift", "error", "no consent", "switched", "other client", "service", "no lab", "worse" })
        {
            using var dir = new Temp();
            using var journal = new Journal(dir.Root);
            var fake = new Device { Issue = issue };
            var kind = issue is "busy" or "no lab" ? Lane : Scan;
            var plan = Plan(kind);
            if (issue == "ethernet") fake.Current = fake.Current with { Type = "Ethernet" };
            if (issue == "no consent") plan = plan with { Upload = null };
            if (issue == "other client") fake.Streaming = true;
            fake.OnMeasure = count =>
            {
                if (count != 2) return;
                if (issue == "game") fake.Game = true;
                if (issue == "lost") fake.Missing = true;
                if (issue == "switched") fake.Current = fake.Current with { Source = "192.0.2.7" };
                if (issue == "error") throw new IOException("measurement failed");
                if (issue == "service") fake.Ready = false;
            };
            var session = new TweakSession(journal, fake, fake, plan, issue == "no lab" ? null : Calibration);
            var result = (await session.TryAsync(_ => { }, default)).Single();
            if (issue == "other client")
            {
                Check(result.Outcome == Outcome.Improved && fake.Streaming && fake.Background && fake.StreamingWrites == 0);
                await Refuses(() => session.KeepAsync([Lane], default));
                continue;
            }
            Check(result.Outcome != Outcome.Improved, issue);
            if (issue == "game") Check(result.Outcome == Outcome.Cancelled);
            if (issue == "worse") Check(result.Outcome == Outcome.Regressed);
            if (issue is "ignored" or "ethernet" or "no lab") Check(session.Status().Single(s => s.Kind == kind).Phase == TweakPhase.Unavailable);
            if (issue is "short" or "no scans" or "busy" or "frames" or "load" or "no consent" or "no lab")
                Check(result.Outcome == Outcome.InsufficientData, issue);
            if (issue == "lost")
            {
                Check(!result.Restored && journal.State.Scan != null);
                fake.Missing = false;
                fake.Streaming = false;
                fake.Background = true;
                await new TweakLease(journal, fake).RestoreAll(default);
            }
            await Refuses(() => session.KeepAsync([kind], default));
            Check(fake.Clean && !journal.State.HasTemporary, issue);
        }
    }

    internal static async Task Recovery()
    {
        var plan = Plan(Lane);
        var rules = Calibration.Plan(plan.Request.GameExecutable!, plan.Request.UplinkBitsPerSecond);
        var cap = rules[1];
        var state = new Qos.PolicyState("", 9_700_000 / 8, 0, 1, 126, -1, 7);
        Check(Qos.Matches(cap, state) && !Qos.Matches(cap, state with { Rate = 9_700_000 }) &&
            !Qos.Matches(cap, state with { Dscp = 2 }) && !Qos.Matches(cap, state with { Template = 0 }) &&
            !Qos.Matches(cap, state with { Extra = true }) && !Qos.Matches(cap, state with { NetworkProfile = 3 }));
        Check(Qos.Matches(rules[0], new(rules[0].Path, 0, 3, 0, 128, 0, 7)));
        var legacy = new TemporaryPolicy(Guid.NewGuid(), @"C:\old.exe", 1_000_000);
        using (var folder = new Temp())
        using (var journal = new Journal(folder.Root))
        {
            var rival = new Device { Issue = "duplicate" };
            var lease = new TweakLease(journal, rival);
            await Refuses(() => lease.Apply(Lane, Fake.Id, rules, () => { }, default));
            await lease.RestoreAll(default);
            Check(!journal.State.HasTemporary && rival.Installed.Single().Role == PolicyRole.DefaultCap,
                "A refused write must not authorize removing another tool's rule.");
        }
        using var temp = new Temp();
        var fake = new Device();
        var oldState = new { Schema = 1, Pending = (JournalEntry?)null, Retained = Array.Empty<JournalEntry>(),
            Qos = new { legacy.Id, legacy.Path, legacy.BitsPerSecond } };
        File.WriteAllText(Path.Combine(temp.Root, "transactions.json"), JsonSerializer.Serialize(oldState));
        using (var journal = new Journal(temp.Root))
        {
            Check(journal.State.Qos == legacy);
            await Refuses(() => Task.Run(() => journal.Write(journal.State with { Policies = rules })));
            await Refuses(() => Task.Run(() => journal.Write(journal.State.Temporary([rules[0], cap with { Id = rules[0].Id }], null))));
            fake.Installed.Add(legacy);
            journal.Write(journal.State.Temporary(rules, null));
            fake.Installed.AddRange(rules);
            fake.Installed[2] = cap with { BitsPerSecond = 1_000_000 };
        }
        using (var service = new Journal(temp.Root))
        {
            Check(service.State.Schema == 2 && service.State.Qos == legacy);
            var lease = new TweakLease(service, fake);
            await Refuses(() => lease.RestoreAll(default));
            Check(fake.Installed.Count == 1 && fake.Installed[0] != cap && service.State.Policies!.Single() == cap && service.State.Qos == null);
            fake.Installed.Add(cap);
            await Refuses(() => lease.RestoreAll(default));
            Check(fake.Installed.Count == 2, "Duplicate rule removed.");
            fake.Installed.Clear();
            await lease.RestoreAll(default);
            Check(service.State.Schema == 1);
        }

        foreach (var kind in new[] { Lane, Scan })
        foreach (var after in new[] { 1, 2 })
        {
            int count = 0;
            using (var worker = new Journal(temp.Root))
            {
                fake.AfterWrite = () =>
                {
                    Check(worker.State.Schema == 2 && worker.State.HasTemporary);
                    if (++count == after) throw new IOException("Worker killed");
                };
                var lease = new TweakLease(worker, fake);
                await Refuses(() => lease.Apply(kind, Fake.Id, rules, () => { }, default));
                Check(count == after);
                // Deliberately abandon the worker without running its finally block.
            }
            using var service = new Journal(temp.Root);
            if (kind == Scan)
            {
                int writes = fake.StreamingWrites;
                await Refuses(() => TemporaryRecovery.RestoreAsync(service, fake, default));
                Check(service.State.Scan != null && fake.StreamingWrites == writes);
                fake.Background = true;
                fake.Streaming = false;
            }
            Check(await TemporaryRecovery.RestoreAsync(service, fake, default));
            Check(fake.Clean && !service.State.HasTemporary);
        }
        var events = new WlanWatch.Events(Fake.Id);
        events.Record(Guid.NewGuid(), 8, 7);
        events.Record(Fake.Id, 8, 8);
        Check(events.LastScan == 0);
        events.Record(Fake.Id, 8, 7);
        Check(events.LastScan != 0);
    }

    private sealed class Device : ITweakDevice, ITweakHost, IScanClient
    {
        public List<TemporaryPolicy> Installed { get; } = [];
        public bool Streaming, Game, Missing;
        public bool Background = true, Ready = true;
        public int StreamingWrites;
        public bool Clean => !Streaming && Background && Installed.Count == 0;
        public Action? AfterWrite;
        public Action<int>? OnMeasure;
        public TaskCompletionSource? PauseCandidate;
        private int measures;
        public bool Automatic;
        public string? Issue;
        public TweakScope Current = new(Fake.Id, "Wireless80211", 1, 1, "192.0.2.2", "192.0.2.1", "192.0.2.4",
            "001122334455/5 GHz/36", @"C:\game.exe", 1, 10, 10_000_000);

        public TweakScope Scope() => Missing ? throw new IOException("Device disappeared") : Current;
        public bool GameRunning() => Game;
        public void RequireReady() { if (!Ready) throw new InvalidOperationException("Service stopped"); }
        public IScanClient Open(Guid adapter) => Missing || adapter != Fake.Id ? throw new IOException("Missing") : this;
        public bool Read(ScanOption option) => option == ScanOption.Streaming ? Streaming : Background;
        public void Set(ScanOption option, bool enabled)
        {
            if (Missing) throw new IOException("Missing");
            if (option == ScanOption.Streaming) { Streaming = enabled; StreamingWrites++; }
            else if (Issue != "ignored") Background = enabled;
            if (option == ScanOption.Streaming ? enabled : !enabled) AfterWrite?.Invoke();
        }
        public void Dispose() { }
        public Task CheckLane(TemporaryPolicy[] expected, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!Installed.SequenceEqual(expected)) throw new InvalidOperationException("Conflicting rules");
            return Task.CompletedTask;
        }
        public Task Install(TemporaryPolicy policy, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Installed.Add(policy);
            if (Issue == "duplicate" && policy.Role == PolicyRole.DefaultCap)
                throw new PolicyNameTakenException(); // External writer won the race after write-ahead.
            AfterWrite?.Invoke();
            return Task.CompletedTask;
        }
        public Task Remove(TemporaryPolicy policy, CancellationToken ct)
        {
            var found = Installed.SingleOrDefault(p => p.Id == policy.Id);
            if (found != null && found != policy) throw new InvalidOperationException("Changed policy");
            Installed.Remove(policy);
            return Task.CompletedTask;
        }

        public async Task<TweakSample> Measure(TweakKind kind, string label, CancellationToken ct)
        {
            bool candidate = kind == Lane ? Installed.Count == 2 : !Background;
            Check(candidate == label.StartsWith('B'));
            if (candidate && PauseCandidate != null)
            {
                PauseCandidate.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            double p95 = !candidate ? Issue == "drift" && label == "A2" ? 40 : 20 : Issue == "worse" ? 45 : 10;
            var stats = new ProbeStatistics(120, 120, 3, 5, 6, 50, 8, 9, .2) { Errors = new(.1, .1, .01) };
            double speed = Issue == "busy" ? 5 : kind == Lane && candidate ? 9.7 : 10;
            var idle = new Phase(label, DateTimeOffset.UnixEpoch.AddMinutes(4 * measures), 35, Current.Target, Current.Gateway,
                Current.Adapter, 1_000_000_000, stats, stats, new(10, .5, 100, 30, Issue == "frames" ? null : new(500, "swap", 5, 7, 8)),
                0, 0, 0, 0, 0, 0, true, []) { Wireless = true, Wifi = new("001122334455", "5 GHz", 36, 500, 500, 500, 500), Source = Current.Source };
            if (Automatic)
            {
                var normal = stats with { Sent=300, Received=300 };
                if (Issue=="flat") p95=20;
                var quiet = idle with { Seconds=Issue=="short" ? 52 : 75, Local=normal,
                    SentMbps=Issue=="busy" ? 4 : 0,
                    Remote=normal with { P95=p95, P99=p95+2, Received=candidate && Issue=="loss" ? 299 : 300 },
                    Machine=idle.Machine with { Frames=null, DpcP95=Issue=="no counters" ? null : .5 } };
                OnMeasure?.Invoke(++measures);
                return new(new(quiet,null), candidate ? Issue=="candidate scans" : Issue!="no scans");
            }
            var busy = idle with { Start = idle.Start.AddSeconds(36), Seconds = Issue == "short" ? 45 : 125,
                Remote = stats with { P95 = p95, P99 = p95 + 2 }, UploadMbps = speed, SentMbps = speed };
            OnMeasure?.Invoke(++measures);
            return new(new(idle, Issue == "load" ? null : busy), !candidate && Issue != "no scans");
        }
    }
}
