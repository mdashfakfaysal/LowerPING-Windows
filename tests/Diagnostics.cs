using System.Net;
using LowerPING;

internal static class Diagnostics
{
    public static async Task Run()
    {
        var reference = IPAddress.Parse("1.1.1.1");
        var path = Network.Path(reference) ?? throw new InvalidOperationException("No IPv4 reference route.");
        var adapter = path.Adapter;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var state = await WindowsSettings.InspectAsync(adapter.Id, timeout.Token);
        Console.WriteLine($"{adapter.Description}, {state.Properties.Length} visible properties");
        foreach (var profile in Enum.GetValues<Profile>())
            Console.WriteLine($"{profile}: {CandidatePlanner.Plan(state, profile, true).Length} supported alternatives with load");
        var phase = await Benchmark.MeasureAsync("Idle", path, 100, 250, null, null, timeout.Token);
        bool wireless = adapter.Type == "Wireless80211";
        var wifi = wireless ? Wlan.Read(adapter.Id, includeNearby: true) : null;
        if (wifi is not null)
            Console.WriteLine($"{wifi.Phy}, signal {wifi.Signal}%, {wifi.Band} channel {wifi.Channel}, " +
                $"Rx/Tx {wifi.RxKbps}/{wifi.TxKbps} kbps, others cached on channel {wifi.CoChannel?.Length.ToString() ?? "unknown"}");
        Console.WriteLine($"Gateway {phase.Local.Received}/100, reference {phase.Remote.Received}/100, comparable {phase.Comparable}.");
        if (phase.Comparable)
            Console.WriteLine(Network.Diagnose(phase.Local, phase.Remote, wireless, wifi));
        else Console.WriteLine("Inconclusive. " + string.Join(" ", phase.Notes));
    }
}
