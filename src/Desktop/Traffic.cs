using System.Diagnostics;
using System.Net;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace LowerPING;

internal sealed class Traffic : IAsyncDisposable
{
    private sealed class Activity
    {
        public long Received, Sent, TotalReceived, TotalSent;
        public HashSet<string> Tcp { get; } = [];
        public HashSet<string> Udp { get; } = [];
    }

    private readonly TraceEventSession session = new("LowerPING-" + Guid.NewGuid().ToString("N"));
    private readonly Task processing;
    private readonly object gate = new();
    private readonly Dictionary<int, Activity> activity = [];
    private readonly Dictionary<int, (string Name, string? Path, long? Started)> identities = [];
    private long last = Stopwatch.GetTimestamp();

    public Traffic(bool intense)
    {
        try
        {
            session.BufferSizeMB = intense ? 128 : 32;
            session.StopOnDispose = true;
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP | KernelTraceEventParser.Keywords.Process);
            var kernel = session.Source.Kernel;
            kernel.ProcessStart += e => ResetPid(e.ProcessID);
            kernel.ProcessStop += e => ResetPid(e.ProcessID);
            kernel.TcpIpSend += e => Add(e.ProcessID, e.size, true, false, e.daddr, e.dport);
            kernel.TcpIpRecv += e => Add(e.ProcessID, e.size, false, false, e.saddr, e.sport);
            kernel.TcpIpSendIPV6 += e => Add(e.ProcessID, e.size, true, false, e.daddr, e.dport);
            kernel.TcpIpRecvIPV6 += e => Add(e.ProcessID, e.size, false, false, e.saddr, e.sport);
            kernel.UdpIpSend += e => Add(e.ProcessID, e.size, true, true, e.daddr, e.dport);
            kernel.UdpIpRecv += e => Add(e.ProcessID, e.size, false, true, e.saddr, e.sport);
            kernel.UdpIpSendIPV6 += e => Add(e.ProcessID, e.size, true, true, e.daddr, e.dport);
            kernel.UdpIpRecvIPV6 += e => Add(e.ProcessID, e.size, false, true, e.saddr, e.sport);
            processing = Task.Factory.StartNew(() => session.Source.Process(), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch { session.Dispose(); throw; }
    }

    private void ResetPid(int pid)
    {
        if (pid <= 4) return;
        lock (gate)
        {
            if (activity.Remove(pid, out var lastActivity))
            {
                var other = Entry(0);
                other.Received += lastActivity.Received;
                other.Sent += lastActivity.Sent;
                other.TotalReceived += lastActivity.TotalReceived;
                other.TotalSent += lastActivity.TotalSent;
            }
            identities.Remove(pid);
        }
    }

    private Activity Entry(int pid)
    {
        if (!activity.TryGetValue(pid, out var entry)) activity[pid] = entry = new();
        return entry;
    }

    private void Add(int pid, int count, bool send, bool udp, IPAddress? remote, int port)
    {
        if (count <= 0 || (remote is not null && IPAddress.IsLoopback(remote))) return;
        lock (gate)
        {
            if (pid <= 4 || (activity.Count >= 8192 && !activity.ContainsKey(pid))) pid = 0;
            var entry = Entry(pid);
            if (send) { entry.Sent += count; entry.TotalSent += count; }
            else { entry.Received += count; entry.TotalReceived += count; }
            var endpoints = udp ? entry.Udp : entry.Tcp;
            if (pid != 0 && remote is not null && endpoints.Count < 32) endpoints.Add($"{new IPEndPoint(remote, port)}");
        }
    }

    private (string Name, string? Path, long? Started) Identify(int pid)
    {
        if (pid == 0) return ("Unattributed / System / Exited", null, null);
        if (identities.TryGetValue(pid, out var identity)) return identity;
        try
        {
            using var current = Process.GetProcessById(pid);
            long? started = null;
            string? path = null;
            try { started = current.StartTime.ToUniversalTime().Ticks; path = current.MainModule?.FileName; }
            catch (System.ComponentModel.Win32Exception) { }
            identity = (current.ProcessName, path, started);
        }
        catch (ArgumentException) { identity = ("Exited process", null, null); }
        catch (InvalidOperationException) { identity = ("Unavailable process", null, null); }
        identities[pid] = identity;
        return identity;
    }

    public TrafficWindow Read(int? includePid = null)
    {
        if (processing.IsCompleted) throw new InvalidOperationException("The ETW consumer stopped.", processing.Exception);
        var now = Stopwatch.GetTimestamp();
        var seconds = Math.Max(.001, Stopwatch.GetElapsedTime(last, now).TotalSeconds);
        last = now;
        lock (gate)
        {
            var ordered = activity.Where(x => x.Key == 0 || x.Value.Received > 0 || x.Value.Sent > 0)
                .OrderByDescending(x => x.Key == 0 || x.Key == includePid).ThenByDescending(x => x.Value.Received + x.Value.Sent).Take(101);
            var rows = ordered.Select(x =>
            {
                var id = Identify(x.Key);
                return new TrafficProcess(x.Key, id.Name, id.Path, id.Started, 8.0 * x.Value.Received / seconds / 1_000_000,
                    8.0 * x.Value.Sent / seconds / 1_000_000, x.Value.TotalReceived, x.Value.TotalSent, x.Value.Tcp.Count, x.Value.Udp.Count,
                    x.Value.Tcp.Take(4).Concat(x.Value.Udp.Take(4)).ToArray());
            }).ToArray();
            foreach (var entry in activity.Values) { entry.Received = 0; entry.Sent = 0; entry.Tcp.Clear(); entry.Udp.Clear(); }
            return new(session.Source.EventsLost, seconds, rows);
        }
    }

    public async ValueTask DisposeAsync()
    {
        session.Dispose();
        await processing;
    }
}
