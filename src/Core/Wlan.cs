using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace LowerPING;

public record WlanNeighbor(string Bssid, string Ssid, int Rssi);
public record WlanSnapshot(string Bssid, string Band, int Channel, int Signal, string Phy, uint RxKbps, uint TxKbps,
    WlanNeighbor[]? CoChannel = null);

public static partial class Wlan
{
    private const int CurrentConnection = 7, ChannelNumber = 8;

    public static unsafe WlanSnapshot? Read(Guid adapter, bool includeNearby = false)
    {
        var handle = Open();
        if (handle == 0) return null;
        try
        {
            if (WlanQueryInterface(handle, in adapter, CurrentConnection, 0, out var length, out var data, 0) != 0) return null;
            WlanSnapshot? snapshot;
            try { snapshot = data == 0 || length < 588 ? null : Connection(new ReadOnlySpan<byte>((void*)data, 588)); }
            finally { WlanFreeMemory(data); }
            if (snapshot is null) return null;
            if (WlanQueryInterface(handle, in adapter, ChannelNumber, 0, out length, out data, 0) == 0)
            {
                try
                {
                    if (length >= 4 && data != 0 && Marshal.ReadInt32(data) is > 0 and <= 233 and var channel)
                        snapshot = snapshot with { Channel = channel };
                }
                finally { WlanFreeMemory(data); }
            }
            if (WlanGetNetworkBssList(handle, in adapter, 0, 3, 0, 0, out data) != 0) return snapshot;
            try
            {
                if (data == 0 || Marshal.ReadInt32(data) is not (>= 8 and <= 16_777_216 and var size)) return snapshot;
                return WithCache(snapshot, new ReadOnlySpan<byte>((void*)data, size), includeNearby);
            }
            finally { WlanFreeMemory(data); }
        }
        finally { WlanCloseHandle(handle, 0); }
    }

    internal static WlanSnapshot? Connection(ReadOnlySpan<byte> data)
    {
        // x64 WLAN_CONNECTION_ATTRIBUTES starts with state, mode and 256 WCHARs. Read only the association.
        if (data.Length < 588 || UInt(data, 0) != 1) return null;
        var association = data[520..];
        var mac = association.Slice(40, 6);
        uint signal = UInt(association, 56);
        if ((mac[0] & 1) != 0 || !mac.ContainsAnyExcept((byte)0) || signal > 100) return null;
        string phy = UInt(association, 48) switch
        {
            2 => "802.11 DSSS", 4 => "802.11a", 5 => "802.11b", 6 => "802.11g", 7 => "802.11n",
            8 => "802.11ac", 9 => "802.11ad", 10 => "802.11ax", 11 => "802.11be", _ => "Unknown"
        };
        return new(Convert.ToHexString(mac), "Unknown", 0, (int)signal, phy, UInt(association, 60), UInt(association, 64));
    }

    internal static WlanSnapshot WithCache(WlanSnapshot link, ReadOnlySpan<byte> data, bool includeNearby)
    {
        // x64 WLAN_BSS_LIST has an eight-byte header and 360-byte WLAN_BSS_ENTRY records. Ignore all IE blobs.
        const int stride = 360;
        if (data.Length < 8 || UInt(data, 0) != data.Length || UInt(data, 4) > (data.Length - 8) / stride) return link;
        var entries = data.Slice(8, (int)UInt(data, 4) * stride);
        uint frequency = 0;
        var current = Convert.FromHexString(link.Bssid);
        for (int i = 0; i < entries.Length; i += stride)
        {
            if (!entries.Slice(i + 40, 6).SequenceEqual(current)) continue;
            uint next = UInt(entries, i + 92);
            if (frequency != 0 && next != frequency) return link;
            frequency = next;
        }
        var (band, channel) = Channel(frequency);
        if (channel == 0 || link.Channel != 0 && link.Channel != channel) return link;
        link = link with { Band = band, Channel = channel };
        if (!includeNearby) return link;
        var nearby = new List<WlanNeighbor>();
        for (int i = 0; i < entries.Length; i += stride)
        {
            var entry = entries.Slice(i, stride);
            var mac = entry.Slice(40, 6);
            uint length = UInt(entry, 0);
            if (UInt(entry, 92) != frequency || mac.SequenceEqual(current) || length > 32 ||
                !mac.ContainsAnyExcept((byte)0) || (mac[0] & 1) != 0) continue;
            string ssid = Encoding.UTF8.GetString(entry.Slice(4, (int)length));
            ssid = string.Concat(ssid.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format));
            nearby.Add(new(Convert.ToHexString(mac), ssid, BinaryPrimitives.ReadInt32LittleEndian(entry[56..])));
        }
        return link with { CoChannel = nearby.OrderByDescending(n => n.Rssi).DistinctBy(n => n.Bssid).ToArray() };
    }

    private static uint UInt(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    internal static (string Band, int Channel) Channel(uint khz) => khz switch
    {
        2_484_000 => ("2.4 GHz", 14),
        >= 2_412_000 and <= 2_472_000 when khz % 5000 == 2000 => ("2.4 GHz", ((int)khz - 2_407_000) / 5000),
        > 5_000_000 and <= 5_895_000 when khz % 5000 == 0 => ("5 GHz", ((int)khz - 5_000_000) / 5000),
        5_935_000 => ("6 GHz", 2),
        >= 5_955_000 and <= 7_115_000 when khz % 5000 == 0 => ("6 GHz", ((int)khz - 5_950_000) / 5000),
        _ => ("Unknown", 0)
    };

    internal static nint Open()
    {
        try { return WlanOpenHandle(2, 0, out _, out var handle) == 0 ? handle : 0; }
        catch (DllNotFoundException) { return 0; }
    }

    [LibraryImport("wlanapi.dll")] private static partial uint WlanOpenHandle(uint version, nint reserved, out uint negotiated, out nint handle);
    [LibraryImport("wlanapi.dll")] internal static partial uint WlanCloseHandle(nint handle, nint reserved);
    [LibraryImport("wlanapi.dll")] private static partial void WlanFreeMemory(nint data);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanSetInterface(nint handle, in Guid adapter, int opcode,
        uint length, in int value, nint reserved);

    internal sealed class ScanClient : IScanClient
    {
        private readonly Guid adapter;
        private nint handle;

        internal ScanClient(Guid id)
        {
            adapter = id;
            handle = Open();
            if (handle == 0) throw new NotSupportedException("The Wi-Fi service is unavailable.");
        }

        public bool Read(ScanOption option)
        {
            if (WlanQueryInterface(handle, in adapter, (int)option, 0, out uint size, out var data, 0) != 0)
                throw new NotSupportedException("Windows could not read the Wi-Fi scan settings.");
            try
            {
                if (size != sizeof(int) || data == 0) throw new NotSupportedException("Invalid Wi-Fi setting readback.");
                return Marshal.ReadInt32(data) != 0;
            }
            finally { if (data != 0) WlanFreeMemory(data); }
        }

        public void Set(ScanOption option, bool enabled)
        {
            int value = enabled ? 1 : 0;
            if (WlanSetInterface(handle, in adapter, (int)option, sizeof(int), in value, 0) != 0)
                throw new NotSupportedException("This Wi-Fi driver rejected the scan setting.");
        }

        public void Dispose()
        {
            if (handle != 0 && WlanCloseHandle(handle, 0) != 0) throw new IOException("Closing the Wi-Fi session failed.");
            handle = 0;
        }
    }
    [LibraryImport("wlanapi.dll")] private static partial uint WlanQueryInterface(nint handle, in Guid adapter, int opcode, nint reserved,
        out uint length, out nint data, nint type);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanGetNetworkBssList(nint handle, in Guid adapter, nint ssid, int type,
        int secure, nint reserved, out nint data);
}

public sealed partial class WlanWatch : SafeHandle
{
    private const uint Msm = 16, Acm = 8;
    private readonly GCHandle context;
    private readonly Events events;
    public int Changes => Volatile.Read(ref events.Changes);
    public int Roams => Volatile.Read(ref events.Roams);
    internal long LastScan => Interlocked.Read(ref events.LastScan);

    internal sealed class Events(Guid adapter)
    {
        internal int Changes, Roams;
        internal long LastScan;

        internal void Record(Guid id, uint source, uint code)
        {
            if (adapter != id) return;
            if (source == Acm && code == 7) Interlocked.Exchange(ref LastScan, DateTimeOffset.UtcNow.UtcTicks);
            if (source != Msm) return;
            // MSM roaming start/end, disassociating, disconnected, adapter removal.
            if (code is 5 or 6 or 9 or 10 or 13) Interlocked.Increment(ref Changes);
            if (code == 6) Interlocked.Increment(ref Roams);
        }
    }

    private WlanWatch(nint client, Guid adapter) : base(0, true)
    {
        SetHandle(client);
        events = new(adapter);
        context = GCHandle.Alloc(events);
    }

    public static unsafe WlanWatch? TryStart(Guid adapter, bool includeScans = false)
    {
        var client = Wlan.Open();
        if (client == 0) return null;
        var watch = new WlanWatch(client, adapter);
        if (WlanRegisterNotification(client, includeScans ? Msm | Acm : Msm, 0, &Notify, GCHandle.ToIntPtr(watch.context), 0, 0) == 0) return watch;
        watch.Dispose();
        return null;
    }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        // WlanCloseHandle waits for callbacks. Never release their context if close failed.
        if (Wlan.WlanCloseHandle(handle, 0) != 0) return false;
        if (context.IsAllocated) context.Free();
        return true;
    }

    [UnmanagedCallersOnly]
    private static unsafe void Notify(uint* data, nint context)
    {
        if (data != null && context != 0 && GCHandle.FromIntPtr(context).Target is Events state)
            state.Record(*(Guid*)(data + 2), data[0], data[1]);
    }

    [LibraryImport("wlanapi.dll")]
    private static unsafe partial uint WlanRegisterNotification(nint handle, uint source, int ignoreDuplicates,
        delegate* unmanaged<uint*, nint, void> callback, nint context, nint reserved, nint previous);
}
