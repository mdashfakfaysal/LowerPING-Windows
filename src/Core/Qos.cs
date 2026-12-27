using System.Globalization;

namespace LowerPING;

// Values observed by the administrator in the multi-stream lab, never supplied by the UI.
public sealed record LaneCalibration(string WindowsVersion, int RateDivisor, int DefaultProtocol, int NetworkProfile, bool SharedCap)
{
    public bool Valid => SharedCap && WindowsVersion == Environment.OSVersion.Version.ToString() &&
        RateDivisor is 1 or 8 && DefaultProtocol is 0 or 3 && NetworkProfile is >= 0 and <= 255;

    internal TemporaryPolicy[] Plan(string path, ulong uplink)
    {
        if (!Valid || uplink is < 500_000 or > 1_000_000_000) throw new ArgumentException("Game lane needs a verified upload rate and policy provider.");
        // Whole multiples of eight even on a provider reporting bytes/s.
        ulong cap = uplink * 97 / 800 * 8;
        return [new(Guid.NewGuid(), path, 0, PolicyRole.Exemption, 1, 3, NetworkProfile),
            new(Guid.NewGuid(), "", cap, PolicyRole.DefaultCap, RateDivisor, DefaultProtocol, NetworkProfile)];
    }
}

// A positive refusal before New-NetQosPolicy is different from an interrupted, possibly completed write.
public sealed class PolicyNameTakenException() : InvalidOperationException("The temporary policy name is already in use.");

public static class Qos
{
    internal record PolicyState(string Path, ulong Rate, int Protocol, int Template = 0, int Precedence = 127,
        int Dscp = -1, int NetworkProfile = 0, bool Extra = false, string? Fingerprint = null);

    public static async Task CheckAvailableAsync(TemporaryPolicy policy, CancellationToken ct)
    {
        Validate(policy);
        if (await FindAsync(policy, ct) is not null) throw new PolicyNameTakenException();
    }

    internal static async Task CheckLaneAsync(IEnumerable<TemporaryPolicy> expected, CancellationToken ct)
    {
        var names = await WindowsSettings.JsonAsync<string[]>("""
            ConvertTo-Json -InputObject @((NetQos\Get-NetQosPolicy -PolicyStore ActiveStore).Name | Where-Object { $_ }) -Compress
            """, ct);
        if (names == null || !names.Order().SequenceEqual(expected.Select(Name).Order()))
            throw new InvalidOperationException("Other active QoS policies prevent a reliable Game lane test.");
        foreach (var policy in expected) await VerifyAsync(policy, ct);
    }

    // The app requests Both. Some Windows providers read that back as an unfiltered
    // protocol (0). Only a newly journaled app cap may accept either representation.
    public static TemporaryPolicy PendingAppCap(string path, ulong rate) =>
        new(Guid.NewGuid(), path, rate, PolicyRole.AppCap, Protocol: -1, NetworkProfile: -1);

    internal static TemporaryPolicy Confirm(TemporaryPolicy policy, PolicyState state)
    {
        if (!Matches(policy, state))
            throw new InvalidOperationException("Windows did not confirm the requested outbound policy.");
        return policy.Role == PolicyRole.AppCap
            ? policy with { Protocol = state.Protocol, NetworkProfile = state.NetworkProfile }
            : policy;
    }

    public static async Task<TemporaryPolicy> InstallAsync(TemporaryPolicy policy, CancellationToken ct)
    {
        await CheckAvailableAsync(policy, ct);
        string script = policy.Role switch
        {
            PolicyRole.DefaultCap => """
                $null = NetQos\New-NetQosPolicy -Name $env:LP_POLICY -Default -Precedence 126 -ThrottleRateActionBitsPerSecond ([uint64]$env:LP_RATE) -PolicyStore ActiveStore -Confirm:$false
                """,
            PolicyRole.Exemption => """
                $null = NetQos\New-NetQosPolicy -Name $env:LP_POLICY -AppPathNameMatchCondition $env:LP_PATH -IPProtocolMatchCondition Both -Precedence 128 -DSCPAction 0 -PolicyStore ActiveStore -Confirm:$false
                """,
            _ => """
                $null = NetQos\New-NetQosPolicy -Name $env:LP_POLICY -AppPathNameMatchCondition $env:LP_PATH -ThrottleRateActionBitsPerSecond ([uint64]$env:LP_RATE) -IPProtocolMatchCondition Both -PolicyStore ActiveStore -Confirm:$false
                """
        };
        var reply = await WindowsSettings.RunMutationAsync(SelectPolicy + "\n" + """
            if ($p.Count -ne 0) { 'LP_NAME_TAKEN'; return }
            """ + "\n" + script, ct, ("LP_POLICY", Name(policy)), ("LP_PATH", policy.Path),
            ("LP_RATE", policy.BitsPerSecond.ToString(CultureInfo.InvariantCulture)));
        if (reply == "LP_NAME_TAKEN") throw new PolicyNameTakenException();
        var state = await FindAsync(policy, ct) ?? throw new InvalidOperationException("The requested policy was not found.");
        return Confirm(policy, state);
    }

    internal static async Task VerifyAsync(TemporaryPolicy policy, CancellationToken ct)
    {
        if (await FindAsync(policy, ct) is not { } state || !Matches(policy, state))
            throw new InvalidOperationException("Windows did not confirm the requested outbound policy.");
    }

    public static async Task RemoveAsync(TemporaryPolicy policy, CancellationToken ct)
    {
        Validate(policy);
        if (await FindAsync(policy, ct) is not { } state) return;
        if (!Matches(policy, state) || string.IsNullOrEmpty(state.Fingerprint))
            throw new InvalidOperationException("Policy changed outside LowerPING. Review it before restoring.");
        await WindowsSettings.RunMutationAsync(SelectPolicy + "\n" + """
            if ($p.Count -ne 1 -or (Get-PolicyFingerprint $p[0]) -cne $env:LP_EXPECTED) {
                throw 'The temporary policy changed before removal.'
            }
            NetQos\Remove-NetQosPolicy -InputObject $p[0] -Confirm:$false
            """, ct, ("LP_POLICY", Name(policy)), ("LP_EXPECTED", state.Fingerprint));
        if (await FindAsync(policy, ct) is not null) throw new InvalidOperationException("The temporary policy remains in ActiveStore.");
    }

    private static string Name(TemporaryPolicy policy) => "LowerPING-" + policy.Id.ToString("N");
    internal static bool Matches(TemporaryPolicy policy, PolicyState state) => Valid(policy) && !state.Extra &&
        (policy is { Role: PolicyRole.AppCap, Protocol: -1 }
            ? state.Protocol is 0 or 3 && state.NetworkProfile is 0 or 7
            : state.Protocol == policy.Protocol && (policy.Role == PolicyRole.Legacy || state.NetworkProfile == policy.NetworkProfile)) &&
        policy.BitsPerSecond / (ulong)policy.RateDivisor == state.Rate &&
        policy.Path.Equals(state.Path, StringComparison.OrdinalIgnoreCase) &&
        policy.Role switch
        {
            PolicyRole.DefaultCap => state is { Template: 1, Precedence: 126, Dscp: -1 },
            PolicyRole.Exemption => state is { Template: 0, Precedence: 128, Dscp: 0 },
            _ => state is { Template: 0, Precedence: 127, Dscp: -1 }
        };

    internal static bool Valid(TemporaryPolicy policy)
    {
        if (policy.Id == Guid.Empty) return false;
        bool app = policy.Role == PolicyRole.AppCap;
        if (app && !((policy.Protocol == -1 && policy.NetworkProfile == -1) ||
            (policy.Protocol is 0 or 3 && policy.NetworkProfile is 0 or 7))) return false;
        if (!app && policy.NetworkProfile is < 0 or > 255) return false;
        bool bounded = policy.BitsPerSecond is >= 256_000 and <= 1_000_000_000;
        if (policy.Role == PolicyRole.DefaultCap)
            return bounded && policy.Path == "" && policy.Protocol is 0 or 3 && policy.RateDivisor is 1 or 8 &&
                policy.BitsPerSecond % 8 == 0;
        return (app || policy.Protocol == 3) && policy.RateDivisor == 1 &&
            ((app || policy.Role == PolicyRole.Legacy) && bounded || policy.Role == PolicyRole.Exemption && policy.BitsPerSecond == 0) &&
            policy.Path is { Length: >= 4 and <= 260 } path && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
            !path[2..].Contains(':') && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static void Validate(TemporaryPolicy policy)
    {
        if (!Valid(policy)) throw new ArgumentException("Invalid temporary QoS policy.");
    }

    private const string SelectPolicy = """
        $p = @(NetQos\Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object { $_.Name -eq $env:LP_POLICY })
        if ($p.Count -gt 1) { throw 'Duplicate policy name.' }
        function Get-PolicyFingerprint($item) {
            $fields = [ordered]@{}
            foreach ($field in ($item.CimInstanceProperties | Sort-Object Name)) { $fields[$field.Name] = $field.Value }
            ConvertTo-Json -InputObject $fields -Compress
        }
        """;

    private static Task<PolicyState?> FindAsync(TemporaryPolicy policy, CancellationToken ct) => WindowsSettings.JsonAsync<PolicyState>(SelectPolicy + "\n" + """
        if ($p.Count -eq 0) { 'null' } else {
            $q = $p[0]
            if ($null -eq $q.PSBase.CimInstanceProperties['IPProtocolMatchCondition'].Value -or $null -eq $q.NetworkProfile) {
                throw 'The policy has no readable protocol or profile.'
            }
            $extra = $q.IPPortMatchCondition -or $q.IPSrcPrefixMatchCondition -or $q.IPDstPrefixMatchCondition -or
                $q.IPSrcPortStartMatchCondition -or $q.IPSrcPortEndMatchCondition -or $q.IPDstPortStartMatchCondition -or
                $q.IPDstPortEndMatchCondition -or $q.URIMatchCondition -or $q.URIRecursiveMatchCondition -or
                $q.NetDirectPortMatchCondition -or $q.UserMatchCondition -or $q.MinBandwidthWeightAction -or
                [int]$q.PriorityValue8021Action -ne -1
            ConvertTo-Json -InputObject @{Path=[string]$q.AppPathNameMatchCondition; Rate=[uint64]$q.ThrottleRateAction;
                Protocol=[int]$q.IPProtocolMatchCondition; Template=[int]$q.TemplateMatchCondition; Precedence=[int]$q.Precedence;
                Dscp=[int]$q.DSCPAction; NetworkProfile=[int]$q.NetworkProfile; Extra=$extra; Fingerprint=(Get-PolicyFingerprint $q)} -Compress
        }
        """, ct, ("LP_POLICY", Name(policy)));
}
