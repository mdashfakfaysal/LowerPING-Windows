namespace LowerPING;

public static partial class Network
{
    public static string Diagnose(ProbeStatistics gateway, ProbeStatistics remote, bool wireless = false, WlanSnapshot? wifi = null)
    {
        if (remote.Sent < 20) return $"Collecting samples · {remote.Sent}/20 reference probes. Leave Home open.";
        if (gateway.Sent == 0) return "Location unclear · no routed gateway. Check the active route under Tests → Adapter.";
        if (gateway.Sent < 20 || gateway.Received == 0)
            return $"Location unclear · {gateway.Received}/{gateway.Sent} gateway replies. Check the active route under Tests → Adapter. Routers can ignore ping.";
        if (remote.Received == 0)
            return $"Location unclear · no reference replies in {remote.Sent} probes. Try another reference IP in Settings.";

        bool irregular = gateway.LossPercent > 10 || (gateway.P95 > 10 && gateway.Jitter > 3);
        bool remoteUnstable = remote.LossPercent > 5 || remote.Jitter > 8 || remote.P95 - remote.Median > 15;
        if (irregular && remoteUnstable)
        {
            string evidence = gateway.LossPercent > 10
                ? $"{gateway.Unanswered}/{gateway.Sent} gateway pings unanswered"
                : $"gateway p95 {gateway.P95:F1} ms, jitter {gateway.Jitter:F1} ms";
            string step = wireless ? WirelessStep(wifi) : "Compare another cable or router port with the same reference.";
            return $"{(wireless ? "Local Wi-Fi" : "Local link")} may be contributing · {evidence}. {step}";
        }
        if (irregular || gateway.LossPercent > 5)
            return $"Gateway evidence unclear · {gateway.Received}/{gateway.Sent} replies, p95 {gateway.P95:F1} ms. Check if your router limits ping.";
        if (gateway.P95 > 10)
            return $"Location unclear · gateway p95 {gateway.P95:F1} ms and reference p95 {remote.P95:F1} ms. Repeat on a quiet link.";
        if (remoteUnstable || remote.Median > 100)
        {
            string evidence = remote.LossPercent > 5
                ? $"{remote.Unanswered}/{remote.Sent} reference pings unanswered" : $"reference p95 {remote.P95:F1} ms";
            return $"Upstream path or endpoint · {evidence}, gateway p95 {gateway.P95:F1} ms. Compare another reference IP in Settings.";
        }
        if (gateway.Unanswered + remote.Unanswered > 0)
            return $"Occasional unanswered pings · gateway {gateway.Unanswered}/{gateway.Sent}, reference {remote.Unanswered}/{remote.Sent}. Repeat on a quiet link.";
        return $"No problem found in this window · gateway p95 {gateway.P95:F1} ms, reference p95 {remote.P95:F1} ms. Try Quick test in Tests to check for queues.";
    }

    private static string WirelessStep(WlanSnapshot? wifi) => wifi switch
    {
        { Signal: < 50 } => $"Signal {wifi.Signal}%. Compare closer to the router.",
        { Band: "2.4 GHz" } => "Compare with 5 GHz near the router if available.",
        { Channel: > 0, CoChannel.Length: > 0 } => $"Check channel {wifi.Channel} use in your router before trying a quieter channel.",
        _ => "Compare gateway latency near the router or on Ethernet."
    };

    public static string DiagnoseLoad(Phase idle, Phase loaded, bool wireless) => DiagnoseLoad(idle, loaded, wireless, out _);

    public static string DiagnoseLoad(Phase idle, Phase loaded, bool wireless, out bool actionable)
    {
        actionable = false;
        if (Benchmark.Bufferbloat(idle, loaded) is not double remote ||
            Benchmark.Bufferbloat(idle, loaded, gateway: true) is not double local)
            return "Inconclusive. Check the phase notes and replies before repeating.";
        string direction = loaded.UploadMbps > 0 ? "upload" : "download";
        string evidence = $"{direction} p95 change · reference {remote:+0.0;-0.0;0} ms, gateway {local:+0.0;-0.0;0} ms";
        if (remote <= 15)
            return $"No clear queueing signal · {evidence}. Repeat during the slowdown.";
        if (!ClearRise(remote, idle.Remote, loaded.Remote))
            return $"Inconclusive · {evidence}. Repeat to separate the rise from sample variation.";
        if (local > 5 && ClearRise(local, idle.Local, loaded.Local))
        {
            actionable = true;
            return $"Possible {(wireless ? "local Wi-Fi" : "local link")} delay · {evidence}. " +
                (wireless ? "Repeat using Ethernet." : "Repeat with another cable or port.");
        }
        if (local > 5 || loaded.Local.P95 > 10 || idle.Local.P95 > 10)
            return $"Location unclear · {evidence}. Repeat when other traffic is quiet.";
        actionable = true;
        return $"Possible queueing on your connection · {evidence}. If the router queues traffic, no Windows tweak will fix it. Check router SQM/QoS.";

        static bool ClearRise(double rise, ProbeStatistics a, ProbeStatistics b) =>
            a.Errors is { } x && b.Errors is { } y && rise > 2 * Math.Sqrt(x.P95 * x.P95 + y.P95 * y.P95);
    }
}
