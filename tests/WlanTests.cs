using System.Buffers.Binary;
using LowerPING;

internal static class WlanTests
{
    public static Task Run()
    {
        static void Check(bool condition, string what)
        {
            if (!condition) throw new InvalidOperationException(what);
        }

        static void Put(Span<byte> bytes, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes[offset..], value);
        var connection = new byte[604];
        Put(connection, 0, 1);
        connection[560] = 0x12;
        Put(connection, 568, 8);
        Put(connection, 576, 75);
        Put(connection, 580, 866700);
        Put(connection, 584, 650000);
        var link = Wlan.Connection(connection) ?? throw new InvalidOperationException("No association.");
        Check(link is { Bssid: "120000000000", Signal: 75, Phy: "802.11ac", RxKbps: 866700, TxKbps: 650000 }, "Association fields");
        Check(Wlan.Connection(connection.AsSpan(0, 587)) is null, "Truncated association");
        connection[0] = 4;
        Check(Wlan.Connection(connection) is null, "Disconnected association");

        Check(Wlan.Channel(2_412_000) == ("2.4 GHz", 1) && Wlan.Channel(2_484_000) == ("2.4 GHz", 14) &&
            Wlan.Channel(5_935_000) == ("6 GHz", 2) && Wlan.Channel(7_115_000) == ("6 GHz", 233) &&
            Wlan.Channel(5_805_001).Channel == 0, "Channel conversion");
        var cache = new byte[8 + 5 * 360];
        Put(cache, 0, cache.Length);
        Put(cache, 4, 5);
        for (int i = 0; i < 5; i++)
        {
            var entry = cache.AsSpan(8 + i * 360, 360);
            Put(entry, 0, i == 3 ? 33 : 4);
            "ab\nc"u8.CopyTo(entry[4..]);
            entry[40] = 0x12;
            entry[41] = i == 4 ? (byte)1 : (byte)i;
            Put(entry, 56, -40 - i);
            Put(entry, 92, i == 2 ? 6_755_000 : 5_805_000); // same channel number in a different band
        }
        var full = Wlan.WithCache(link, cache, true);
        Check(full is { Channel: 161, Band: "5 GHz", CoChannel: [{ Ssid: "abc", Bssid: "120100000000", Rssi: -41 }] },
            "Exclude self, other bands, malformed and duplicate BSSIDs");
        Check(Wlan.WithCache(link, cache, false).CoChannel is null, "No implicit neighbor list");
        Check(Wlan.WithCache(link with { Channel = 36 }, cache, true).Band == "Unknown", "Stale cached channel");
        Put(cache, 4, int.MaxValue);
        Check(Wlan.WithCache(link, cache, true) == link, "Invalid BSS count");

        var id = Guid.NewGuid();
        var events = new WlanWatch.Events(id);
        events.Record(Guid.NewGuid(), 16, 5);
        events.Record(id, 8, 5);
        events.Record(id, 16, 8);
        Check(events.Changes == 0, "Ignore another interface, unrelated source and signal fluctuations");
        foreach (uint code in new uint[] { 5, 6, 10 }) events.Record(id, 16, code);
        Check(events.Changes == 3 && events.Roams == 1, "Roam boundaries and disconnect");
        return Task.CompletedTask;
    }
}
