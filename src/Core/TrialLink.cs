namespace LowerPING;

internal sealed record WifiWindow(string Bssid, string Band, int Channel, uint MinRx, uint MaxRx, uint MinTx, uint MaxTx)
{
    internal static WifiWindow? From(WlanSnapshot? value) =>
        value is { Bssid.Length: 12, Band: "2.4 GHz" or "5 GHz" or "6 GHz", Channel: > 0, RxKbps: > 0, TxKbps: > 0 }
            ? new(value.Bssid, value.Band, value.Channel, value.RxKbps, value.RxKbps, value.TxKbps, value.TxKbps) : null;

    internal WifiWindow? Combine(WifiWindow? other)
    {
        if (other is null || Bssid != other.Bssid || Channel != other.Channel || Band != other.Band) return null;
        uint minRx = Math.Min(MinRx, other.MinRx), maxRx = Math.Max(MaxRx, other.MaxRx);
        uint minTx = Math.Min(MinTx, other.MinTx), maxTx = Math.Max(MaxTx, other.MaxTx);
        if (maxRx > minRx * 1.25 || maxTx > minTx * 1.25) return null;
        return new(Bssid, Band, Channel, minRx, maxRx, minTx, maxTx);
    }
}

// Used sequentially by the worker's connectivity checks and each measured phase.
public sealed class TrialLink(NetworkPath expected)
{
    public bool Wireless => expected.Adapter.Type == "Wireless80211";
    internal WifiWindow? Window { get; private set; }

    public bool Observe(NetworkPath? path) => Observe(path, Wireless ? Wlan.Read(expected.Adapter.Id) : null);

    internal bool Observe(NetworkPath? path, WlanSnapshot? snapshot)
    {
        if (path is null || path.Adapter.Id != expected.Adapter.Id || path.Adapter.Status != "Up" ||
            path.Adapter.Type != expected.Adapter.Type || path.Target != expected.Target ||
            path.Gateway != expected.Gateway || path.Source != expected.Source) return false;
        if (!Wireless) return path.Adapter.LinkBits == expected.Adapter.LinkBits;
        var sample = WifiWindow.From(snapshot);
        var next = Window is null ? sample : Window.Combine(sample);
        if (next is null) return false;
        Window = next;
        return true;
    }

    public static bool Comparable(params Phase[] phases)
    {
        if (phases.Length == 0) return false;
        var first = phases[0];
        var window = first.Wifi;
        foreach (var phase in phases)
        {
            if (!phase.Comparable || phase.Adapter != first.Adapter || phase.Target != first.Target ||
                phase.Gateway != first.Gateway || phase.Source != first.Source || phase.Wireless != first.Wireless) return false;
            if (first.Wireless)
            {
                window = window?.Combine(phase.Wifi);
                if (window is null) return false;
            }
            else if (phase.LinkBits != first.LinkBits) return false;
        }
        return true;
    }

    internal static bool Comparable(IEnumerable<TrialRun> trials) =>
        Comparable(trials.SelectMany(t => t.Loaded is null ? [t.Idle] : new[] { t.Idle, t.Loaded }).ToArray());
}
