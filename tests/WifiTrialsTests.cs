using System.Text.Json;
using LowerPING;

internal static class WifiTrialsTests
{
    public static async Task Run()
    {
        static void Check(bool pass, string reason)
        {
            if (!pass) throw new InvalidOperationException(reason);
        }

        var adapter = new Adapter(Fake.Id, 5, 5, "Wi-Fi", "Test", "Wireless80211", "Up", 800_000_000,
            1500, 1500, "", "", "", 1, 1, 0, 0);
        var path = new NetworkPath("1.1.1.1", adapter, "192.0.2.1", "192.0.2.10");
        var changed = path with { Adapter = adapter with { LinkBits = 760_000_000 } };
        var radio = new WlanSnapshot("020000000001", "5 GHz", 161, 80, "802.11ac", 800000, 640000);
        var slower = radio with { RxKbps = 640000, TxKbps = 512000 };
        var moved = radio with { Bssid = "020000000002" };
        var link = new TrialLink(path);
        Check(link.Observe(path, radio) && link.Observe(changed, slower), "Bounded Wi-Fi rate change rejected.");
        foreach (var bad in new WlanSnapshot?[] { null, moved, radio with { Channel = 36 }, radio with { Band = "6 GHz" },
            radio with { RxKbps = 0 }, slower with { RxKbps = 639999 }, slower with { TxKbps = 511999 },
            radio with { RxKbps = 800001 }, radio with { TxKbps = 640001 } })
            Check(!link.Observe(changed, bad), "Missing, changed or out-of-band Wi-Fi accepted.");
        Check(!link.Observe(path with { Source = "192.0.2.11" }, radio) && !link.Observe(path with { Gateway = null }, radio),
            "Changed route accepted.");
        var wired = path with { Adapter = adapter with { Type = "Ethernet" } };
        Check(!new TrialLink(wired).Observe(wired with { Adapter = wired.Adapter with { LinkBits = 760_000_000 } }, null),
            "Wired link speed change accepted.");

        var stats = new ProbeStatistics(160, 160, 3, 6, 7, 30, 10, 12, .5);
        var idle = new Phase("Idle", DateTimeOffset.UnixEpoch, 32, path.Target, path.Gateway, adapter.Id,
            adapter.LinkBits, stats, stats, new(30, 1, 100, 30, new(2000, "swap", 5, 6, 7)), 0, 0, 0, 0, 0, 0, true, [])
            { Wireless = true, Wifi = WifiWindow.From(radio), Source = path.Source };
        var load = idle with { UploadMbps = 10, SentMbps = 10, Remote = stats with { P95 = 30, P99 = 35 } };
        var next = load with { LinkBits = changed.Adapter.LinkBits, Wifi = WifiWindow.From(slower), Remote = stats with { P95 = 20, P99 = 25 } };
        var roamed = next with { Wifi = WifiWindow.From(moved) };
        Check(Benchmark.Bufferbloat(idle, next) == 10 && Benchmark.Bufferbloat(idle, roamed) is null,
            "Directional latency did not account for Wi-Fi.");
        var serialized = JsonSerializer.Serialize(next);
        Check(!serialized.Contains(radio.Bssid) && !TrialLink.Comparable(idle, JsonSerializer.Deserialize<Phase>(serialized)!),
            "Saved reports must omit BSSIDs and cannot substitute for live evidence.");

        var before = new TrialRun(idle, load);
        var after = new TrialRun(idle, next);
        const Profile mode = Profile.ExtremeCompetitivePerformance;
        Check(Decisions.Evaluate(mode, [before, before], [after, after]).Outcome == Outcome.Improved,
            "Bounded rate variation invalidated a stable trial.");
        Check(Decisions.Evaluate(mode, [before, before], [after, new(idle, roamed)]).Outcome == Outcome.Inconclusive,
            "Changed BSSID allowed retention.");

        using var temp = new Temp();
        using var journal = new Journal(temp.Root);
        var device = new Fake();
        var report = await new Experiments(journal, device).RunAsync(device.Change, mode, true,
            (_, _) => Task.FromResult(device.Value == "1" ? before : new TrialRun(idle, roamed)),
            _ => Task.CompletedTask, _ => { }, CancellationToken.None);
        Check(!report.Retained && device.Writes.SequenceEqual(["0", "1"]) && journal.State.Pending is null,
            "Expected immediate verified rollback after a changed association.");
    }
}
