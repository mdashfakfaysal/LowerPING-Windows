using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace LowerPING;

internal static partial class Worker
{
    private const string ServiceName = "LowerPINGRecovery";
    private static readonly string InstallFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LowerPING");
    private static readonly string RecoveryFolder = Path.Combine(InstallFolder, "Recovery");
    private const string PipePrefix = "LowerPING-";

    public static bool Installed => string.Equals(Environment.ProcessPath, Path.Combine(InstallFolder, "LowerPING.exe"), StringComparison.OrdinalIgnoreCase);

    public static async Task LaunchAsync(string command, object? payload, Action<Notice> update, CancellationToken ct)
    {
        using var pipe = await ConnectAsync(command, payload, ct);
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        using var cancel = ct.Register(() => { try { pipe.WriteByte(1); } catch (IOException) { } catch (InvalidOperationException) { } });
        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.Length > 512_000) throw new InvalidDataException("Worker response exceeds the protocol limit.");
            var notice = JsonSerializer.Deserialize<Notice>(line) ?? throw new InvalidDataException("Empty worker response.");
            update(notice);
            if (notice.Done) return;
        }
        throw new IOException("The worker disconnected. The recovery service will check for an unfinished change.");
    }

    public static TweakEngine CreateTweakEngine(Func<BoostRequest> current, Func<LoadPlan?> upload, Func<FramePlan?> frames) =>
        new(current, async (request, ct) =>
        {
            if (!Installed) throw new InvalidOperationException("Install LowerPING to enable recoverable tweaks.");
            var plan = new TweakPlan(request, upload(), frames());
            if (plan.Frames != null) plan = plan with { Frames = FrameInput.Resolve(plan.Frames.File, plan.Frames.Pid, ct) };
            return await ConnectAsync("boost", plan, ct);
        }, () =>
        {
            bool wifi = IPAddress.TryParse(current().Target, out var ip) && Network.IsProbeTarget(ip) &&
                Network.Path(ip)?.Adapter.Type == "Wireless80211";
            return [new(TweakKind.GameLane, Installed ? TweakPhase.Off : TweakPhase.Unavailable,
                Installed ? "Game lane needs a lab check and can slow local and NAS uploads and reset app DSCP markings." : "Install LowerPING to use Game lane."),
                new(TweakKind.ScanBlocker, Installed && wifi ? TweakPhase.Off : TweakPhase.Unavailable,
                    !wifi ? "Scan blocker needs Wi-Fi." : Installed ? "Scan blocker is off." : "Install LowerPING to use Scan blocker.")];
        });

    private static async Task<NamedPipeServerStream> ConnectAsync(string command, object? payload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string name = PipePrefix + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 65536);
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory };
            foreach (string argument in new[] { "--worker", name, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), command }) start.ArgumentList.Add(argument);
            if (payload is not null) start.ArgumentList.Add(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(payload)));
            using var process = await Task.Run(() => Process.Start(start)) ?? throw new InvalidOperationException("Elevated worker could not start.");
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connect.CancelAfter(TimeSpan.FromSeconds(15));
            var connecting = pipe.WaitForConnectionAsync(connect.Token);
            if (await Task.WhenAny(connecting, process.WaitForExitAsync(connect.Token)) == connecting) await connecting;
            else throw new InvalidOperationException("Elevated worker exited before connecting. Use the same Windows account for consent.");
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || pid != process.Id)
                throw new UnauthorizedAccessException("Unexpected process connected to the worker channel.");
            return pipe;
        }
        catch { pipe.Dispose(); throw; }
    }

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length is < 4 or > 5 || !IsAdmin() || !args[1].StartsWith(PipePrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(args[1][PipePrefix.Length..], "N", out _) || !uint.TryParse(args[2], out uint expectedServer) ||
            (args.Length == 5 && args[4].Length > 16_384)) return 2;
        using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        using var ct = new CancellationTokenSource();
        try { await pipe.ConnectAsync(10000, ct.Token); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.TimeoutException) { return 2; }
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint actualServer) || actualServer != expectedServer ||
            !SameUser((int)actualServer) || !SameFrontend((int)actualServer)) return 2;
        if (args[3] == "boost" && args.Length == 5)
        {
            try
            {
                RequireTweakService();
                var plan = Parse<TweakPlan>(args[4]);
                using var journal = new Journal(RecoveryFolder);
                await TweakWorker.RunAsync(pipe, journal, plan, Calibration(), RequireTweakService, ct.Token);
                return 0;
            }
            catch (Exception ex)
            {
                try { await TweakWorker.ReportFailureAsync(pipe, ex.Message); }
                catch (Exception failed) when (failed is IOException or OperationCanceledException) { }
                return 1;
            }
        }
        bool disconnected = false;
        _ = WatchForCancel(pipe, ct);
        object sendLock = new();
        void Send(Notice notice)
        {
            lock (sendLock)
            {
                if (disconnected) return;
                try
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(notice) + "\n");
                    pipe.WriteAsync(line.AsMemory(), deadline.Token).AsTask().GetAwaiter().GetResult();
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
                {
                    disconnected = true;
                    ct.Cancel();
                }
            }
        }
        void Update(string text) => Send(new(text));
        try
        {
            switch (args[3])
            {
                case "trace" or "trace-intense" when args.Length == 4:
                    await using (var traffic = new Traffic(args[3] == "trace-intense"))
                    {
                        Update("Collecting ETW TCP/UDP transfer events.");
                        using var window = new PeriodicTimer(TimeSpan.FromSeconds(args[3] == "trace-intense" ? 1 : 2));
                        while (await window.WaitForNextTickAsync(ct.Token)) Send(new("ETW traffic window", Traffic: traffic.Read()));
                    }
                    break;
                case "experiment" when args.Length == 5:
                    var report = await RunNicAsync(Parse<NicRequest>(args[4]), Update, ct.Token);
                    Send(new(report.Decision.Reason, Experiment: report));
                    break;
                case "qos" when args.Length == 5:
                    var qos = Parse<QosRequest>(args[4]);
                    if (Protection.RunningGame(qos.Game) != null)
                        throw new InvalidOperationException("End the protected game before testing a background upload.");
                    using (var guard = CancellationTokenSource.CreateLinkedTokenSource(ct.Token))
                    {
                        var monitor = Protection.CancelOnGameAsync(qos.Game, _ => Update("Game detected. Stopping the trial and checking rollback."), guard);
                        try { await RunQosAsync(qos, Update, guard.Token); }
                        catch (OperationCanceledException) when (guard.IsCancellationRequested && !ct.IsCancellationRequested)
                        { throw new InvalidOperationException("A game started. Check the recovery messages before retrying."); }
                        finally { await guard.CancelAsync(); await monitor; }
                    }
                    break;
                case "verify-recovery" when args.Length == 4:
                    RequireInstallation();
                    using (var journal = new Journal(RecoveryFolder))
                    {
                        await TemporaryRecovery.RestoreAsync(journal, ct.Token);
                        await new Experiments(journal, new WindowsAdapterControl()).RecoverPendingAsync(ct.Token);
                        if (journal.State.HasTemporary || journal.State.Pending != null)
                            throw new IOException("Recovery is still pending.");
                        Send(new("No pending changes remain. Saved driver choices were left in place.", RecoveryVerified: true));
                    }
                    break;
                case "restore" when args.Length == 4:
                    RequireInstallation();
                    using (var journal = new Journal(RecoveryFolder))
                        Update(await RestoreAsync(journal, all: false, ct.Token) ? "The original state was restored and verified." : "No saved change to restore.");
                    break;
                default:
                    throw new InvalidOperationException("Unknown worker command.");
            }
            Send(new("Finished", Done: true));
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Send(new("Cancelled", Done: true)); return 0; }
        catch (Exception ex) { Send(new(ex.Message, Done: true, Error: true)); return 1; }
    }

    private static T Parse<T>(string payload) => JsonSerializer.Deserialize<T>(Convert.FromBase64String(payload)) ?? throw new ArgumentException("Invalid worker request.");

    private static async Task WatchForCancel(Stream pipe, CancellationTokenSource ct)
    {
        try { await pipe.ReadExactlyAsync(new byte[1], ct.Token); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
        try { ct.Cancel(); } catch (ObjectDisposedException) { }
    }

    private static void RequireInstallation()
    {
        if (!Installed || !IsAdmin() || !LocalPath.NoReparsePoints(new DirectoryInfo(InstallFolder)) ||
            !LocalPath.NoReparsePoints(new DirectoryInfo(RecoveryFolder))) throw new InvalidOperationException("Install LowerPING to enable recoverable system changes.");
        using var service = new ServiceController(ServiceName);
        if (service.Status != ServiceControllerStatus.Running) throw new InvalidOperationException("Start the LowerPING Recovery Service before changing settings.");
    }

    private static bool IsAdmin()
    {
        using var who = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(who).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static readonly string Marker = Path.Combine(RecoveryFolder, "tweak-service.v2");

    private static void RequireTweakService()
    {
        RequireInstallation();
        if (!File.Exists(Marker) || !LocalPath.NoReparsePoints(new FileInfo(Marker)))
            throw new InvalidOperationException("Update the recovery service before using Boost.");
        using var marker = File.Open(Marker, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new BinaryReader(marker);
        using var service = Process.GetProcessById(reader.ReadInt32());
        if (service.HasExited || service.SessionId != 0 || service.StartTime.ToUniversalTime().Ticks != reader.ReadInt64())
            throw new InvalidOperationException("A compatible recovery service is required.");
    }

    private static LaneCalibration? Calibration()
    {
        var file = new FileInfo(Path.Combine(RecoveryFolder, "game-lane.lab.json"));
        if (!file.Exists || file.Length > 1024 || !LocalPath.NoReparsePoints(file)) return null;
        try { return JsonSerializer.Deserialize<LaneCalibration>(File.ReadAllBytes(file.FullName)); }
        catch (JsonException) { return null; }
    }

    private static NetworkPath PathFor(string ip)
    {
        if (!IPAddress.TryParse(ip, out var target) || !Network.IsProbeTarget(target)) throw new ArgumentException("A unicast IP reference is required.");
        return Network.Path(target) ?? throw new InvalidOperationException("The reference IP has no available route.");
    }

    private static async Task<ExperimentReport> RunNicAsync(NicRequest request, Action<string> update, CancellationToken ct)
    {
        RequireInstallation();
        request.Load?.Validate();
        if (!Enum.IsDefined(request.Profile) || !CandidatePlanner.IsAllowed(request.Keyword)) throw new ArgumentException("Unsupported experiment.");
        if (Protection.RunningGame(request.Game) is { } game) throw new InvalidOperationException($"Close {game} before a test that may restart an adapter.");
        var path = PathFor(request.Target);
        if (path.Adapter.Id != request.AdapterId || path.Gateway is null) throw new InvalidOperationException("The candidate must target the active adapter with a reachable gateway.");
        using var journal = new Journal(RecoveryFolder);
        RequireInstallation();
        if (journal.State.HasTemporary) throw new InvalidOperationException("A temporary tweak needs recovery.");
        var adapter = new WindowsAdapterControl();
        var state = await adapter.Inspect(request.AdapterId, ct);
        var link = new TrialLink(path);
        var change = new Change(state.Adapter, request.Keyword, request.Original, request.Candidate);
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var protection = Protection.CancelOnGameAsync(request.Game, game => update($"{game} opened during the trial. Restoring baseline."), guard);
        try
        {
            return await new Experiments(journal, adapter).RunAsync(change, request.Profile, request.Load?.Enabled == true,
                (name, token) => Benchmark.RunAsync(name, path, request.Profile, request.Load, request.Frames, update, token, link),
                token => Connectivity(path, link, token), update, guard.Token, request.Batch, RequireInstallation);
        }
        finally { await guard.CancelAsync(); await protection; }
    }

    private static async Task Connectivity(NetworkPath expected, TrialLink link, CancellationToken ct)
    {
        using var remote = new Probe();
        using var gateway = new Probe();
        for (int retry = 0; retry < 12; retry++)
        {
            ct.ThrowIfCancellationRequested();
            var route = PathForOrNull(expected.Target);
            using var watch = link.Wireless ? WlanWatch.TryStart(expected.Adapter.Id) : null;
            if (link.Wireless && watch is null) throw new IOException("Cannot verify Wi-Fi stability without change notifications.");
            if (link.Observe(route))
            {
                var replies = await Task.WhenAll(remote.SendAsync(IPAddress.Parse(expected.Target), ct), gateway.SendAsync(IPAddress.Parse(expected.Gateway!), ct));
                if (replies.All(x => x.Milliseconds.HasValue))
                {
                    await Task.Delay(750, ct);
                    if (link.Observe(PathForOrNull(expected.Target)) && (watch is null || watch.Changes == 0)) return;
                }
            }
            await Task.Delay(750, ct);
        }
        throw new IOException("The original route, stable link and both ICMP references could not be verified.");
    }

    private static NetworkPath? PathForOrNull(string ip) => Network.Path(IPAddress.Parse(ip));

    private static async Task RunQosAsync(QosRequest request, Action<string> update, CancellationToken ct)
    {
        RequireInstallation();
        if (request.BitsPerSecond is < 256_000 or > 1_000_000_000) throw new ArgumentOutOfRangeException(nameof(request), "Enter a cap from 0.256 to 1000 Mbps.");
        var path = PathFor(request.Target);
        var identity = ProcessIdentity(request);
        using var journal = new Journal(RecoveryFolder);
        RequireInstallation();
        if (journal.State.Pending is not null || journal.State.HasTemporary) throw new InvalidOperationException("An unfinished change needs recovery.");
        await using var traffic = new Traffic(request.Intense);
        var policy = Qos.PendingAppCap(identity, request.BitsPerSecond);
        bool verified = false;
        try
        {
            var a1 = await QosPhase("A1 · original", ct);
            double cap = request.BitsPerSecond / 1_000_000.0;
            if (a1.Rate < cap * 1.25) throw new InvalidOperationException("The selected process did not sustain upload above the requested cap. No policy was applied.");
            if (Protection.RunningGame(request.Game) != null)
                throw new InvalidOperationException("A protected game opened. No policy was applied.");
            ct.ThrowIfCancellationRequested();
            await Qos.CheckAvailableAsync(policy, ct);
            RequireInstallation();
            journal.Write(journal.State with { Qos = policy });
            try
            {
                policy = await Qos.InstallAsync(policy, ct);
                journal.Write(journal.State with { Qos = policy });
            }
            catch (PolicyNameTakenException)
            {
                journal.Write(journal.State with { Qos = null });
                throw;
            }
            var b = await QosPhase("B · temporary outbound cap", ct);
            await RemovePolicyAsync(journal, ct);
            var a2 = await QosPhase("A2 · original restored", ct);
            verified = TrialLink.Comparable(a1.Phase, b.Phase, a2.Phase) && a2.Rate >= cap * 1.25 && Math.Abs(a1.Rate - a2.Rate) <= Math.Min(a1.Rate, a2.Rate) * .30 &&
                b.Rate >= cap * .65 && b.Rate <= cap * 1.15 && b.Rate <= Math.Min(a1.Rate, a2.Rate) * .8;
            var a1P95 = a1.Phase.Remote.P95;
            var a2P95 = a2.Phase.Remote.P95;
            var bP95 = b.Phase.Remote.P95;
            bool improved = verified && a1P95.HasValue && a2P95.HasValue && bP95.HasValue &&
                Math.Min(a1P95.Value, a2P95.Value) - bP95.Value > Math.Max(1, Math.Abs(a1P95.Value - a2P95.Value)) &&
                b.Phase.Remote.P99 <= Math.Min(a1.Phase.Remote.P99 ?? 0, a2.Phase.Remote.P99 ?? 0) &&
                b.Phase.Remote.Unanswered <= Math.Min(a1.Phase.Remote.Unanswered, a2.Phase.Remote.Unanswered);
            update((verified ? "Outbound cap corroborated by ETW." : "Outbound cap effectiveness was inconclusive.") +
                (improved ? " Reference p95 improved against both baselines." : " A latency benefit was not established.") + " Temporary policy removed.");
        }
        finally
        {
            if (journal.State.Qos?.Id == policy.Id)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                await RemovePolicyAsync(journal, timeout.Token);
                update("Temporary policy removed and verified by readback.");
            }
        }

        async Task<(double Rate, Phase Phase)> QosPhase(string label, CancellationToken token)
        {
            if (ProcessIdentity(request) != identity) throw new InvalidOperationException("Process identity changed.");
            update(label);
            await Task.Delay(2000, token);
            var before = traffic.Read(request.Pid);
            var phase = await Benchmark.MeasureAsync(label, path, 60, 200, null, null, token);
            var after = traffic.Read(request.Pid);
            if (ProcessIdentity(request) != identity || after.EventsLost != before.EventsLost || !phase.Comparable)
                throw new InvalidOperationException("Traffic attribution or route changed during the trial.");
            var process = after.Processes.SingleOrDefault(x => x.Pid == request.Pid && x.StartedUtcTicks == request.StartedUtcTicks);
            double rate = process?.UploadMbps ?? 0;
            update($"{label}: ETW {rate:F2} Mbps upload, reference p95 {phase.Remote.P95:F2} ms, p99 {phase.Remote.P99:F2} ms, {phase.Remote.Unanswered}/{phase.Remote.Sent} unanswered.");
            return (rate, phase);
        }
    }

    private static string ProcessIdentity(QosRequest request)
    {
        using var process = Process.GetProcessById(request.Pid);
        if (request.Pid < 5 || process.StartTime.ToUniversalTime().Ticks != request.StartedUtcTicks ||
            process.SessionId != Process.GetCurrentProcess().SessionId || Protection.DefaultGames.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase) ||
            string.Equals(process.ProcessName, Path.GetFileNameWithoutExtension(request.Game), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Select a current background process from your own session.");
        if (!SameUser(request.Pid)) throw new UnauthorizedAccessException("The background process belongs to a different Windows user.");
        var path = process.MainModule?.FileName ?? throw new InvalidOperationException("Could not establish the executable path.");
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        if (!LocalPath.IsSafeFile(path, ".exe", 4L * 1024 * 1024 * 1024) || path.StartsWith(windows, StringComparison.OrdinalIgnoreCase) ||
            path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The selected executable is outside the QoS allowlist.");
        return path;
    }

    private static bool SameFrontend(int pid)
    {
        try
        {
            using var client = Process.GetProcessById(pid);
            using var worker = Process.GetCurrentProcess();
            return client.SessionId == worker.SessionId && client.MainModule?.FileName is string file &&
                file.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is Win32Exception or ArgumentException or InvalidOperationException) { return false; }
    }

    private static bool SameUser(int pid)
    {
        using var handle = OpenProcess(0x1000, false, pid);
        if (handle.IsInvalid || !OpenProcessToken(handle, 8, out var token)) return false;
        using (token)
        using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
        using (var user = WindowsIdentity.GetCurrent()) return owner.User == user.User;
    }

    private static async Task<bool> RemovePolicyAsync(Journal journal, CancellationToken ct)
    {
        if (journal.State.Qos is not { } policy) return false;
        await Qos.RemoveAsync(policy, ct);
        journal.Write(journal.State with { Qos = null });
        return true;
    }

    private static async Task<bool> RestoreAsync(Journal journal, bool all, CancellationToken ct)
    {
        bool temporary = await TemporaryRecovery.RestoreAsync(journal, ct);
        if (temporary && !all && journal.State.Pending == null) return true;
        var experiments = new Experiments(journal, new WindowsAdapterControl());
        bool restored = await experiments.RestoreLatestAsync(ct);
        while (all && restored && await experiments.RestoreLatestAsync(ct)) { }
        return restored;
    }

    public static async Task<int> EmergencyAsync(bool uninstall)
    {
        if (!IsAdmin() || !Installed) return 2;
        try
        {
            using var journal = new Journal(RecoveryFolder);
            using var time = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await RestoreAsync(journal, all: uninstall, time.Token);
            if (uninstall && journal.State is not { Pending: null, HasTemporary: false, Retained.Length: 0 })
                throw new IOException("Recovery is incomplete. Uninstall stopped.");
            return 0;
        }
        catch (Exception ex) { LogRecovery(ex); return 1; }
    }

    public static void RunService() => ServiceBase.Run(new RecoveryService());

    private sealed class RecoveryService : ServiceBase
    {
        private readonly CancellationTokenSource stop = new();
        private Task? operation;
        public RecoveryService() { ServiceName = Worker.ServiceName; CanStop = true; }
        protected override void OnStart(string[] args) => operation = Task.Run(WatchAsync);
        protected override void OnStop() { stop.Cancel(); operation?.Wait(TimeSpan.FromSeconds(12)); }

        private async Task WatchAsync()
        {
            using var marker = AdvertiseVersion();
            string? lastError = null;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
            try
            {
                do
                {
                    try
                    {
                        using var journal = new Journal(RecoveryFolder);
                        try { await TemporaryRecovery.RestoreAsync(journal, stop.Token); }
                        finally { await new Experiments(journal, new WindowsAdapterControl()).RecoverPendingAsync(stop.Token); }
                        lastError = null;
                    }
                    catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (ex.Message != lastError) { LogRecovery(ex); lastError = ex.Message; }
                    }
                } while (await timer.WaitForNextTickAsync(stop.Token));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }

        private static FileStream? AdvertiseVersion()
        {
            FileStream? stream = null;
            try
            {
                if (!Installed || !LocalPath.NoReparsePoints(new DirectoryInfo(RecoveryFolder)) ||
                    File.Exists(Marker) && !LocalPath.NoReparsePoints(new FileInfo(Marker))) return null;
                stream = new FileStream(Marker, FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete,
                    4096, FileOptions.DeleteOnClose);
                using var process = Process.GetCurrentProcess();
                using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
                writer.Write(process.Id);
                writer.Write(process.StartTime.ToUniversalTime().Ticks);
                return stream;
            }
            catch (Exception ex) { stream?.Dispose(); LogRecovery(ex); return null; }
        }
    }

    private static void LogRecovery(Exception ex)
    {
        try { EventLog.WriteEntry("Application", "LowerPING recovery: " + ex.Message, EventLogEntryType.Warning); }
        catch (Exception logFailure) when (logFailure is InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception) { }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}
