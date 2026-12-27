using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LowerPING;

public enum Profile { Balanced, Competitive, ExtremeCompetitivePerformance, WiFiStability, Custom }

public record DriverAdapter(Guid Id, string Name, string PnPDeviceId, string DriverVersion, string DriverDate, string Status, string LinkSpeed,
    bool HardwareInterface, string MediaType, string? Duplex);

public record DriverProperty(string Keyword, string Label, string[] Current, string[] Values, string[] Labels, int? Minimum, int? Maximum, int? Step)
{
    public bool Permits(string value) => value.Length is > 0 and <= 8 && value.All(char.IsAsciiDigit) &&
        (Values.Contains(value, StringComparer.Ordinal) ||
         (Values.Length == 0 && Minimum is >= 0 && Maximum >= Minimum && Step is > 0 &&
          int.TryParse(value, out var number) && number >= Minimum && number <= Maximum && (number - Minimum.Value) % Step == 0));

    public string Describe(string value)
    {
        int i = Array.IndexOf(Values, value);
        return i >= 0 && i < Labels.Length ? $"{Labels[i]} ({value})" : value;
    }
}

public record DriverState(DriverAdapter Adapter, DriverProperty[] Properties);
public record Candidate(string Keyword, string Label, string Before, string After, string Hypothesis);

public static class CandidatePlanner
{
    private static readonly Dictionary<string, (string Hypothesis, bool Extreme, bool NeedsLoad)> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["*InterruptModeration"] = ("Less interrupt coalescing may shorten receive delays. More interrupts can increase DPC and frame times.", false, false),
        ["*EEE"] = ("Changing Energy Efficient Ethernet may affect idle packet delay and power use.", false, false),
        ["*SelectiveSuspend"] = ("Changing selective suspend may affect delays after idle and device power use.", false, false),
        ["*NumRssQueues"] = ("A different hardware queue count may improve receive processing or reduce cross-core contention.", true, true),
        ["*MaxRssProcessors"] = ("A different number of RSS processors may balance receive work with rendering.", true, true),
        ["*RSSProfile"] = ("A driver-advertised RSS distribution profile may improve locality or reduce rendering contention.", true, true),
        ["*RSS"] = ("Changing receive distribution may alter contention under load.", true, true),
        ["*ReceiveBuffers"] = ("Smaller queues may reduce residence time. Larger queues may help when the NIC drops packets.", true, true),
        ["*TransmitBuffers"] = ("A different transmit ring size may trade bandwidth for latency or reduce drops.", true, true),
        ["*RscIPv4"] = ("Less receive coalescing may improve responsiveness during competing TCP transfers.", true, true),
        ["*RscIPv6"] = ("Less receive coalescing may improve responsiveness during competing IPv6 TCP transfers.", true, true),
        ["*LsoV2IPv4"] = ("Changing TCP segmentation may affect packet scheduling under load.", true, true),
        ["*LsoV2IPv6"] = ("Changing IPv6 TCP segmentation may affect packet scheduling under load.", true, true),
        ["*FlowControl"] = ("Changing pause-frame behavior may reduce stalling or increase drops during contention.", true, true),
        ["*IPChecksumOffloadIPv4"] = ("A driver-specific offload interaction may affect timing under load.", true, true),
        ["*TCPChecksumOffloadIPv4"] = ("A driver-specific TCP offload interaction may affect timing under load.", true, true),
        ["*TCPChecksumOffloadIPv6"] = ("A driver-specific TCP offload interaction may affect timing under load.", true, true),
        ["*UDPChecksumOffloadIPv4"] = ("A driver-specific UDP offload interaction may affect timing under load.", true, true),
        ["*UDPChecksumOffloadIPv6"] = ("A driver-specific UDP offload interaction may affect timing under load.", true, true)
    };

    public static bool IsAllowed(string keyword) => Rules.ContainsKey(keyword);
    public static bool NeedsLoad(string keyword) => Rules.TryGetValue(keyword, out var rule) && rule.NeedsLoad;

    public static bool TargetsIdle(string keyword) => keyword.Equals("*EEE", StringComparison.OrdinalIgnoreCase) ||
        keyword.Equals("*SelectiveSuspend", StringComparison.OrdinalIgnoreCase);

    public static Candidate[] Plan(DriverState state, Profile profile, bool withLoad)
    {
        if (!state.Adapter.HardwareInterface || state.Adapter.Status != "Up" || string.IsNullOrWhiteSpace(state.Adapter.PnPDeviceId) ||
            string.IsNullOrWhiteSpace(state.Adapter.DriverVersion) || profile is Profile.Balanced or Profile.WiFiStability) return [];
        bool extreme = profile is Profile.ExtremeCompetitivePerformance or Profile.Custom;
        return Rules.Where(x => (!x.Value.Extreme || extreme) && (!x.Value.NeedsLoad || withLoad))
            .SelectMany(rule => state.Properties.Where(property => property.Keyword.Equals(rule.Key, StringComparison.OrdinalIgnoreCase))
                .Where(p => p.Current.Length == 1 && p.Permits(p.Current[0]))
                .SelectMany(p => Alternatives(p).Select(value => new Candidate(p.Keyword, p.Label, p.Current[0], value, rule.Value.Hypothesis))))
            .ToArray();
    }

    private static IEnumerable<string> Alternatives(DriverProperty property)
    {
        string current = property.Current[0];
        bool count = property.Keyword.ToUpperInvariant() is "*RECEIVEBUFFERS" or "*TRANSMITBUFFERS" or "*NUMRSSQUEUES" or "*MAXRSSPROCESSORS";
        if (!count && property.Values.Length > 0)
            return property.Values.Where(v => v != current && property.Permits(v)).Distinct().Take(10);

        var culture = System.Globalization.CultureInfo.InvariantCulture;
        int original = int.Parse(current, culture);
        if (!count)
            return new[] { original - (long)property.Step!.Value, original + (long)property.Step.Value }
                .Select(i => i.ToString(culture)).Where(property.Permits);

        // Aim for half and double. Some drivers publish a discrete list instead of a range.
        string? Closest(double target, bool smaller)
        {
            if (property.Values.Length > 0)
                return property.Values.Where(property.Permits).Select(v => (Text: v, Number: int.Parse(v, culture)))
                    .Where(v => smaller ? v.Number < original : v.Number > original)
                    .OrderBy(v => Math.Abs(v.Number - target)).Select(v => v.Text).FirstOrDefault();

            int min = property.Minimum!.Value, step = property.Step!.Value;
            int last = (Math.Min(99_999_999, property.Maximum!.Value) - min) / step;
            int index = Math.Clamp((int)Math.Round((target - min) / step), 0, last);
            return (min + index * step).ToString(culture);
        }

        return new[] { Closest(original * .5, true), Closest(original * 2.0, false) }.OfType<string>()
            .Where(property.Permits).Where(v => Math.Abs(int.Parse(v, culture) - original) >= Math.Max(1, original * .25));
    }
}

internal sealed class DriverWriteDeclinedException() : InvalidOperationException("The driver value changed before application. No write was attempted.");

public static class WindowsSettings
{
    private const string AdapterFormat = "@{Id=[guid]$a.InterfaceGuid; Name=$a.Name; PnPDeviceId=$a.PnPDeviceID; DriverVersion=$a.DriverVersion; DriverDate=[string]$a.DriverDate; Status=[string]$a.Status; LinkSpeed=$a.LinkSpeed; HardwareInterface=[bool]$a.HardwareInterface; MediaType=[string]$a.MediaType; Duplex=[string]$a.FullDuplex}";
    private const string SelectAdapter = """
        $a = @(NetAdapter\Get-NetAdapter -IncludeHidden | Where-Object { $_.InterfaceGuid -and [guid]$_.InterfaceGuid -eq [guid]$env:LP_ADAPTER })
        if ($a.Count -ne 1) { throw 'The selected adapter is unavailable or ambiguous.' }
        $a = $a[0]
        $alias = [WildcardPattern]::Escape($a.Name)
        """;

    public static async Task<DriverAdapter[]> AdaptersAsync(CancellationToken ct) => (await JsonAsync<DriverAdapter[]>(
        "[object[]]$result = @(NetAdapter\\Get-NetAdapter -IncludeHidden | ForEach-Object { $a=$_; " + AdapterFormat + " }); ConvertTo-Json -InputObject $result -Compress", ct)) ?? [];

    public static async Task<DriverState> InspectAsync(Guid id, CancellationToken ct) =>
        await JsonAsync<DriverState>(SelectAdapter + "\n" + """
        function ParseRange($value) {
            $number = 0
            if ([int]::TryParse([string]$value, [ref]$number)) { return $number }
            return $null
        }
        $properties = @(NetAdapter\Get-NetAdapterAdvancedProperty -Name $alias -IncludeHidden -ErrorAction SilentlyContinue |
          Where-Object { $_.InstanceID -like ($a.InterfaceGuid + '::*') } | ForEach-Object {
            @{Keyword=$_.RegistryKeyword; Label=$_.DisplayName; Current=@($_.RegistryValue | Where-Object { $null -ne $_ });
              Values=@($_.ValidRegistryValues | Where-Object { $null -ne $_ }); Labels=@($_.ValidDisplayValues | Where-Object { $null -ne $_ });
              Minimum=(ParseRange $_.NumericParameterMinValue); Maximum=(ParseRange $_.NumericParameterMaxValue); Step=(ParseRange $_.NumericParameterStepValue)}
        })
        """ + "\nConvertTo-Json -InputObject @{Adapter=" + AdapterFormat + "; Properties=$properties} -Depth 5 -Compress", ct, ("LP_ADAPTER", id.ToString()))
        ?? throw new InvalidOperationException("Windows returned no adapter state.");

    internal static async Task SetAsync(DriverAdapter adapter, string keyword, string expected, string value, CancellationToken ct)
    {
        if (!CandidatePlanner.IsAllowed(keyword) || !Digits(expected) || !Digits(value)) throw new ArgumentException("Setting is outside the mutation allowlist.");
        var response = await RunMutationAsync(SelectAdapter + "\n" + """
            if (!$a.HardwareInterface -or $a.PnPDeviceID -cne $env:LP_DEVICE -or $a.DriverVersion -cne $env:LP_DRIVER -or [string]$a.DriverDate -cne $env:LP_DATE) { throw 'Adapter or driver identity changed.' }
            $p = @(NetAdapter\Get-NetAdapterAdvancedProperty -Name $alias -IncludeHidden -RegistryKeyword ([WildcardPattern]::Escape($env:LP_KEY)) |
                Where-Object { $_.RegistryKeyword -eq $env:LP_KEY -and $_.InstanceID -like ($a.InterfaceGuid + '::*') })
            if ($p.Count -ne 1 -or @($p[0].RegistryValue).Count -ne 1 -or $p[0].RegistryValue[0] -cne $env:LP_EXPECTED) { 'LP_VALUE_CHANGED'; return }
            $allowed = @($p[0].ValidRegistryValues | Where-Object { $null -ne $_ })
            if ($allowed.Count -gt 0) {
                if ($env:LP_VALUE -cnotin $allowed) { throw 'Driver does not advertise the requested value.' }
            } else {
                $n = [int]$env:LP_VALUE
                $min=0; $max=0; $step=0
                if (![int]::TryParse([string]$p[0].NumericParameterMinValue, [ref]$min) -or ![int]::TryParse([string]$p[0].NumericParameterMaxValue, [ref]$max) -or
                    ![int]::TryParse([string]$p[0].NumericParameterStepValue, [ref]$step) -or $step -le 0 -or $n -lt $min -or $n -gt $max -or (($n - $min) % $step -ne 0)) { throw 'Driver range does not permit the requested value.' }
            }
            NetAdapter\Set-NetAdapterAdvancedProperty -InputObject $p[0] -RegistryValue @($env:LP_VALUE) -Confirm:$false
            """, ct, ("LP_ADAPTER", adapter.Id.ToString()), ("LP_DEVICE", adapter.PnPDeviceId), ("LP_DRIVER", adapter.DriverVersion),
            ("LP_DATE", adapter.DriverDate), ("LP_KEY", keyword), ("LP_EXPECTED", expected), ("LP_VALUE", value));
        if (response == "LP_VALUE_CHANGED") throw new DriverWriteDeclinedException();
    }

    public static async Task<string> StackAsync(CancellationToken ct) => await RunAsync("""
        'DEFAULT ROUTES (Windows route + interface metric)'
        NetTCPIP\Get-NetRoute -DestinationPrefix '0.0.0.0/0','::/0' -ErrorAction SilentlyContinue | ForEach-Object {
            $r=$_; $i=NetTCPIP\Get-NetIPInterface -InterfaceIndex $r.InterfaceIndex -AddressFamily $r.AddressFamily -ErrorAction SilentlyContinue
            [pscustomobject]@{Interface=$r.InterfaceAlias; Destination=$r.DestinationPrefix; NextHop=$r.NextHop; Route=$r.RouteMetric; InterfaceMetric=$i.InterfaceMetric; Total=($r.RouteMetric+$i.InterfaceMetric)}
        } | Sort-Object Total | Format-Table -AutoSize | Out-String -Width 160
        'TCP TEMPLATES'
        NetTCPIP\Get-NetTCPSetting | Select-Object SettingName,AutoTuningLevelLocal,CongestionProvider,EcnCapability,Timestamps | Format-Table | Out-String -Width 160
        'ADAPTER BINDINGS'
        NetAdapter\Get-NetAdapterBinding -AllBindings | Select-Object Name,DisplayName,ComponentID,Enabled | Format-Table | Out-String -Width 160
        'RSS / POWER MANAGEMENT'
        NetAdapter\Get-NetAdapterRss -ErrorAction SilentlyContinue | Select-Object Name,Enabled,NumberOfReceiveQueues,Profile,BaseProcessorNumber,MaxProcessors | Format-Table | Out-String -Width 160
        NetAdapter\Get-NetAdapterPowerManagement -ErrorAction SilentlyContinue | Select-Object Name,SelectiveSuspend,DeviceSleepOnDisconnect | Format-Table | Out-String -Width 160
        'WIRELESS CONNECTION (Windows WLAN output)'
        if ((Get-Service -Name WlanSvc -ErrorAction SilentlyContinue).Status -eq 'Running') {
            & (Join-Path ([Environment]::SystemDirectory) 'netsh.exe') wlan show interfaces
            if ($LASTEXITCODE -ne 0) { throw "netsh wlan show interfaces exited with $LASTEXITCODE." }
        } else {
            'Wireless LAN service is not installed or running.'
        }
        """, ct);

    public static Task<string> CompareDnsAsync(string name, System.Net.IPAddress? resolver, CancellationToken ct)
    {
        if (name.Length > 253 || Uri.CheckHostName(name) != UriHostNameType.Dns || !name.Contains('.') || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
            throw new ArgumentException("Enter a fully qualified DNS name in ASCII or Punycode.");
        if (resolver is not null && !Network.IsProbeTarget(resolver)) throw new ArgumentException("Enter a unicast resolver IP.");
        return RunAsync("""
            $rows = @(foreach ($record in 'A','AAAA') {
                foreach ($method in 'Local cache only','Windows DNS configuration','Explicit resolver') {
                    if ($method -eq 'Explicit resolver' -and !$env:LP_RESOLVER) { continue }
                    $params = @{Name=$env:LP_NAME; Type=$record; DnsOnly=$true; NoHostsFile=$true; QuickTimeout=$true}
                    if ($method -eq 'Local cache only') { $params.CacheOnly=$true }
                    if ($method -eq 'Explicit resolver') { $params.Server=$env:LP_RESOLVER }
                    $ok=0; $sum=0.0
                    for ($i=0; $i -lt 3; $i++) {
                        $watch=[Diagnostics.Stopwatch]::StartNew()
                        try {
                            $answers=@(DnsClient\Resolve-DnsName @params | Where-Object IPAddress)
                            if ($answers.Count -gt 0) { $ok++; $sum += $watch.Elapsed.TotalMilliseconds }
                        } catch { }
                    }
                    $mean=if ($ok -gt 0) { [Math]::Round($sum / $ok, 2) } else { 'unavailable' }
                    [pscustomobject]@{Method=$method; Record=$record; Replies="$ok / 3"; MeanMs=$mean}
                }
            })
            $rows | Format-Table -AutoSize | Out-String -Width 140
            """, ct, ("LP_NAME", name.TrimEnd('.') + "."), ("LP_RESOLVER", resolver?.ToString() ?? ""));
    }

    private static bool Digits(string value) => value.Length is > 0 and <= 8 && value.All(char.IsAsciiDigit);

    internal static async Task<T?> JsonAsync<T>(string script, CancellationToken ct, params (string Name, string Value)[] arguments) =>
        JsonSerializer.Deserialize<T>(await RunAsync(script, ct, arguments), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

    internal static Task<string> RunMutationAsync(string script, CancellationToken ct, params (string Name, string Value)[] arguments)
    {
        using var parent = Process.GetCurrentProcess();
        var recovery = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LowerPING", "Recovery");
        return RunAsync(WriterGuard + "\n" + script, ct, [.. arguments,
            ("LP_WRITER", Path.Combine(recovery, "transactions.next")),
            ("LP_PARENT", parent.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("LP_CREATED", parent.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
    }

    internal const string WriterGuard = """
        $writer = [IO.File]::Open($env:LP_WRITER, 'OpenOrCreate', 'ReadWrite', 'None')
        $owner = [Diagnostics.Process]::GetProcessById([int]$env:LP_PARENT)
        if ($owner.HasExited -or $owner.StartTime.ToUniversalTime().Ticks -ne [long]$env:LP_CREATED) { throw 'The original worker has exited.' }
        """;

    internal static async Task<string> RunAsync(string script, CancellationToken ct, params (string Name, string Value)[] arguments)
    {
        string system = Environment.SystemDirectory;
        const string prefix = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); ";
        var start = new ProcessStartInfo(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = system, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(prefix + script)) })
            start.ArgumentList.Add(arg);
        start.Environment["PSModulePath"] = Path.Combine(system, "WindowsPowerShell", "v1.0", "Modules");
        foreach (var (name, value) in arguments) start.Environment[name] = value;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows PowerShell could not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException("Windows management call exceeded 45 seconds.");
        }
        var errors = (await stderr).Trim();
        if (process.ExitCode != 0) throw new InvalidOperationException(errors.Length == 0 ? $"Windows management exited with {process.ExitCode}." : errors);
        return (await stdout).Trim();
    }
}
