# LowerPING Boost engine

## Automatic Wi-Fi Boost

On an installed Wi-Fi connection, Home selects only Scan blocker for an automatic trial. The worker rejects any simultaneous upload, frame plan, Game lane request or uplink value in this mode. It requests four alternating 300-probe windows about 75 seconds each. Both baselines must contain a Windows scan completion, both candidates must lack one. Missing evidence ends the trial early. Every applied window is explicitly restored before judging the result.

This mode only holds a temporary Windows WLAN request for the current session. It does not modify NIC properties, the renderer, process priorities or traffic policies. Frame evidence and saturation are outside this idle network test. It cannot establish FPS, in-game or loaded latency improvements. CPU, DPC, packet replies, counter errors, stable route, Wi-Fi association, quiet traffic and baseline variation remain checks. Both pairs must improve reference p95 beyond the measurement error, baseline drift, 5% and 1 ms thresholds. The worker rechecks eligibility before applying the result. Stop, exit or use Turn Boost off to release the requests.

## Advanced integration

Create one engine per window with `Worker.CreateTweakEngine(() => CurrentBoostRequest(), () => ApprovedUploadPlan(), () => LiveFramePlan())`. These three callbacks belong to the frontend. The first returns the current target, executable, measured uplink and selected kinds. The second must return an explicitly approved upload-only HTTPS `LoadPlan` with a per-phase budget. The third supplies a compatible representative live PresentMon CSV and PID. Pass null from either evidence callback if unavailable. No bandwidth endpoint or consent is inferred from an uplink number. The shared `BoostRequest` cannot carry that approval or frame input and `KeepAsync` cannot observe a changed UI selection on its own.

Show the potential NAS slowdown and app marking change **before** starting. Call `TryAsync`, display outcome, reason and restoration separately, then pass only requested improved kinds to `KeepAsync` on that same instance. Call `RestoreAsync` with individual kinds or both. Await `DisposeAsync` on close. The pipe also closes on frontend process exit. Initial unelevated status is advisory. Privileged eligibility, actual readback and any pending work are checked by the worker. The native frontend supplies these callbacks in the desktop app.

The authenticated worker runs one trial batch. It polls safety conditions every second, checks at mutation boundaries and periodically rechecks held settings. The case-sensitive frontend selection check is intentionally conservative. Worker identity includes interface GUID and indices, link type, source, gateway, target, Wi-Fi association, game path, size, modification time and uplink. The association stays in memory. A game detected during testing cancels the test. Starting it after testing is expected. The worker accepts no new path or result in a keep message. A fresh worker cannot reuse evidence.

Each kind gets A1/B1/A2/B2 against the restored original. Each run starts with 120 idle probes at 300 ms spacing. Game lane uses another 120 during upload, Scan blocker 420 during upload. Allow approximately 5 and 11 minutes respectively before warm-ups, validation and cleanup. Budget for **four** approved loaded phases per kind, up to eight total. The existing generator counts warm-up against each budget. Insufficient evidence can stop a test early.

* Game lane requires a 0.5–1000 Mbps measured uplink, an executable and the local lab described below. Baseline controlled upload must reach 99–103% of that rate. Candidate upload must reach 90–98%. Windows receives a 97% cap. The Competitive 95% throughput floor still applies to each pair. This is intentionally strict. A variable uplink can make a valid test impossible.
* Scan blocker requires Wi-Fi and at least 120 seconds of measured upload per run. Each baseline needs an ACM scan completion inside that window. A candidate with a completion cannot qualify. No scan is requested. An ACM event can be initiated by another application. It is evidence of an opportunity for interference, not proof of the cause of a ping spike.
* Both use the existing `Decisions.Evaluate(Profile.Competitive, ...)` loaded hypothesis, both endpoints, original noise, frame, machine, link, throughput, loss and regression checks. A displayed gain is the mean paired reduction in loaded reference p95, even when the qualifying statistic was gateway latency or p99. Only an improved, restored trial qualifies. Independent wins do not prove that the combination helps.
* `Restored=false` requires recovery. Never represent it as off. Read [recovery](../RECOVERY.md) before a live test. If the worker dies mid-write, do not delete files or manually clear the journal.

## What Microsoft documents

[New-NetQosPolicy](https://learn.microsoft.com/en-us/powershell/module/netqos/new-netqospolicy) documents the unmatched-traffic meaning of `-Default`, higher precedence winning conflicts, TCP and UDP matching, optional throttle, and ActiveStore loss on reboot. [Manage QoS Policy](https://learn.microsoft.com/en-us/windows-server/networking/technologies/qos/qos-policy-manage) describes single-policy application and executable specificity. We use a real DSCP 0 action with precedence 128, no throttle, and a default rule at 126. An actionless rule is unnecessary and unverified. A wildcard covers unmatched LAN traffic too. The default parameter set has no negative LAN-prefix filter. A NAS copy can slow down. Reject competing policies.

The cmdlet specifies bits/s. Some example prose disagrees with the displayed rates. [MSFT_NetQosPolicySettingData](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/qoswmiprov/msft-netqospolicysettingdata) labels the underlying rate bytes/s and zero when unused. Use literal numeric inputs. Do not infer the raw readback scale or a shared bucket across connections and processes from the name. Neither the cmdlet nor the [QoS overview](https://learn.microsoft.com/en-us/windows-server/networking/technologies/qos/qos-policy-top) settles aggregation. A machine-specific positive lab result is required.

[WLAN_INTF_OPCODE](https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/ne-wlanapi-wlan_intf_opcode) describes connected-only votes. Any client can enable streaming or disable background scanning. Disconnect resets streaming to off and background scanning to on. [WlanCloseHandle](https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/nf-wlanapi-wlanclosehandle) documents closing the session without a guarantee for these votes. [Set](https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/nf-wlanapi-wlansetinterface) and [query](https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/nf-wlanapi-wlanqueryinterface) accept Windows BOOL values. Readback proves the reported state only. [WlanScan](https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/nf-wlanapi-wlanscan) describes roughly one minute between service requests and possible absence of scans while connected. [ACM notifications](https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/ne-wlanapi-wlan_notification_acm-r1) provide completion events.

## Consent-only lab A — Game lane

**Not run.** Use an isolated test PC, an owner-controlled LAN peer already accepting iperf3 and an approved transfer budget. Never open firewall ports or use a public speed server for this procedure. Stop if the PC is in use or already has policies. The example peer IP and paths are placeholders. Use two existing trusted copies with different paths and names, and a recent approved iperf3 supporting TCP pacing. Do not install anything as part of this check. On the peer run these in two terminals, then Ctrl+C in each when finished.

```powershell
iperf3 -s -p 5201
iperf3 -s -p 5202
```

In an **ordinary** PowerShell on the test PC, set the actual addresses and paths. These tests send data for eight seconds per invocation. A four-stream 8 Mbps-per-stream run can send about 32 MB of payload. Allow about 200 MB on the LAN for the first pass plus protocol overhead. Pacing is not a hard byte limit. No WAN transfer is required. Establish an unconstrained baseline well above 4 Mbps for both programs. If the baseline is slow or unstable the check cannot establish a cap.

```powershell
$peer = '192.168.1.50'
$other = 'C:\Lab\other\iperf3.exe'
$game = 'C:\Lab\game\game-test.exe'
& $other -c $peer -t 8 -b 8000000 -P 4
& $game  -c $peer -t 8 -b 8000000 -P 1
& $game  -c $peer -t 8 -u -b 8000000 -P 1
```

In a separate **elevated Windows PowerShell** on the test PC use the same game path. This creates only two GUID-named ActiveStore policies. All non-exempt outgoing TCP/UDP, including LAN copies, may slow until cleanup. Keep this shell open. The prompt inside the try block holds the policies while you run the next block in the ordinary shell.

```powershell
$ErrorActionPreference = 'Stop'
$game = (Get-Item -LiteralPath 'C:\Lab\game\game-test.exe').FullName
if (@(Get-NetQosPolicy -PolicyStore ActiveStore).Count) { throw 'Existing policies. Stop.' }
$tag = 'LP-Lab-' + [guid]::NewGuid().ToString('N')
$ex = "$tag-app"
$cap = "$tag-cap"
$tag
function Read-LabPolicy([string]$name) {
    $rows = @(Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object { $_.Name -ceq $name })
    if ($rows.Count -ne 1) { throw "Missing or duplicate $name" }
    $rows[0]
}
function Get-LabShape($row) {
    $fields = [ordered]@{}
    foreach ($field in ($row.CimInstanceProperties | Sort-Object Name)) { $fields[$field.Name] = $field.Value }
    ConvertTo-Json -InputObject $fields -Compress
}
$owned = @{}
try {
    New-NetQosPolicy -PolicyStore ActiveStore -Name $ex -Precedence 128 -AppPathNameMatchCondition $game -IPProtocolMatchCondition Both -DSCPAction 0 -Confirm:$false
    $appRow = Read-LabPolicy $ex
    $owned[$ex] = Get-LabShape $appRow
    New-NetQosPolicy -PolicyStore ActiveStore -Name $cap -Precedence 126 -Default -ThrottleRateActionBitsPerSecond ([uint64]4000000) -Confirm:$false
    $capRow = Read-LabPolicy $cap
    $owned[$cap] = Get-LabShape $capRow
    $owned.Values
    Read-Host 'Run the ordinary-shell checks, save the receiver totals, then press Enter for cleanup'
} finally {
    foreach ($name in @($cap,$ex)) {
        if (!$owned.ContainsKey($name)) { continue }
        try {
            $row = Read-LabPolicy $name
            if ((Get-LabShape $row) -cne $owned[$name]) { throw "Changed $name. Review manually." }
            Remove-NetQosPolicy -InputObject $row -Confirm:$false
        } catch { Write-Warning $_ }
    }
    Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object { $_.Name -in @($cap,$ex) } | Format-List *
}
```

While paused, run these in the **ordinary** shell. Use fresh connections and inspect receiver totals. For the process check add the two simultaneous receiver rates. A four-stream sum near 16 Mbps or two processes near 8 Mbps combined would disqualify the design. UDP sender totals alone cannot establish delivery.

```powershell
& $other -c $peer -t 8 -b 8000000 -P 1
& $other -c $peer -t 8 -b 8000000 -P 4
& $other -c $peer -t 8 -u -b 8000000 -P 4
$job = Start-Job -ScriptBlock { param($exe,$ip) & $exe -c $ip -t 8 -b 8000000 -p 5202 } -ArgumentList $other,$peer
try { & $other -c $peer -t 8 -b 8000000 -p 5201; Receive-Job $job -Wait }
finally { Stop-Job $job; Remove-Job $job }
& $game -c $peer -t 8 -b 8000000 -P 1
& $game -c $peer -t 8 -u -b 8000000 -P 1
```

For the mixed-protocol check, still during the pause and with approval for another 16 MB plus overhead, run the following. Add the TCP and UDP rates over the overlapping seconds. Check both programs actually ran simultaneously. A test without overlap is inconclusive.

```powershell
$job = Start-Job -ScriptBlock { param($exe,$ip) & $exe -c $ip -u -t 8 -b 8000000 -p 5202 } -ArgumentList $other,$peer
try { & $other -c $peer -t 8 -b 8000000 -p 5201; Receive-Job $job -Wait }
finally { Stop-Job $job; Remove-Job $job }
```

Press Enter in the elevated shell. Require no lab rows remaining. In the ordinary shell run `& $other -c $peer -t 8 -b 8000000 -P 1` and verify the original rate is back. If creation succeeded but inspection failed, search by the printed tag, verify every field manually before removing the exact input object, or wait for an owner-approved reboot to clear ActiveStore. Never remove by wildcard.

Only proceed when all capped receiver totals stay close to 4 Mbps across stream and process counts, the exempt application stays near its original 8 Mbps on both protocols, and the LAN cost is accepted. Repeat with the peer's IPv6 address in `$peer` where used. Approve additional traffic separately. Inspect the CIM shapes against `Qos.Matches`, including template 1 on default, template 0 and protocol 3 on the app, no extra conditions, priority -1, unused throttle 0, DSCP -1/0 respectively, and matching network profiles. If any result is unclear, leave Game lane unavailable.

Only with separate authorization after passing, in the same elevated session, record the tested conventions for an installed matching build. This creates a protected lab record, never a policy. The app cannot create it. A rate of 4000000 means raw bits/s, 500000 means raw bytes/s. Other values require investigation. Confirm the OS version matches the .NET worker.

```powershell
$record = Join-Path $env:ProgramFiles 'LowerPING\Recovery\game-lane.lab.json'
if (Test-Path -LiteralPath $record) { throw 'Review existing calibration first.' }
$raw = [uint64]$capRow.ThrottleRateAction
if ($raw -notin @(4000000,500000)) { throw 'Unknown rate scale.' }
$data = [ordered]@{ WindowsVersion = [Environment]::OSVersion.Version.ToString()
    RateDivisor = [int](4000000 / $raw)
    DefaultProtocol = [int]$capRow.IPProtocolMatchCondition
    NetworkProfile = [int]$capRow.NetworkProfile
    SharedCap = $true }
[IO.File]::WriteAllText($record, ($data | ConvertTo-Json -Compress))
```

Undo that assertion with `Remove-Item -LiteralPath $record` only for the file just created. Retire it before uninstall or after networking changes. The app requires a matching Windows version. It cannot detect all provider changes.


## Consent-only lab B — WLAN vote lifetime

**Partially verified.** A TP-Link Wireless USB Adapter passed explicit rollback with the production Wi-Fi lease in an isolated journal. See [the short check](../TESTING.md). Forced exit, implicit cleanup and reconnection remain unverified. Use a dedicated connected Wi-Fi lab PC and two ordinary Windows PowerShell windows. If Windows denies a request, stop and record the error. Only retry elevated with separate owner consent. No scans, adapter restarts, policy changes or connection changes are needed for the first checks. A request may reduce roaming responsiveness. Close other streaming tools and do not use this test on an active call.

Run this setup in **both** windows. Substitute the exact Wi-Fi alias. The helper queries or sets only opcodes 2 and 3. Its readout is background scan followed by streaming.

```powershell
$ErrorActionPreference = 'Stop'
$id = [guid](Get-NetAdapter -Name 'Wi-Fi').InterfaceGuid
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.ComponentModel;
public static class LabWifi {
    [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint v, IntPtr r, out uint n, out IntPtr h);
    [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr h, IntPtr r);
    [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr h, ref Guid id, int op, IntPtr r, out uint size, out IntPtr data, IntPtr type);
    [DllImport("wlanapi.dll")] static extern uint WlanSetInterface(IntPtr h, ref Guid id, int op, uint size, ref int data, IntPtr r);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr data);
    static void Check(uint rc) { if (rc != 0) throw new Win32Exception((int)rc); }
    public static IntPtr Open() { uint v; IntPtr h; Check(WlanOpenHandle(2,IntPtr.Zero,out v,out h)); return h; }
    public static void Close(IntPtr h) { Check(WlanCloseHandle(h,IntPtr.Zero)); }
    static int Read(IntPtr h, Guid id, int op) {
        IntPtr p; uint size;
        Check(WlanQueryInterface(h,ref id,op,IntPtr.Zero,out size,out p,IntPtr.Zero));
        try { if (size != 4 || p == IntPtr.Zero) throw new Exception("Bad BOOL"); return Marshal.ReadInt32(p)==0 ? 0 : 1; }
        finally { WlanFreeMemory(p); }
    }
    public static string State(IntPtr h, Guid id) { return Read(h,id,2) + "," + Read(h,id,3); }
    public static void Set(IntPtr h, Guid id, int op, int value) {
        if ((op!=2 && op!=3) || (value!=0 && value!=1)) throw new ArgumentException();
        Check(WlanSetInterface(h,ref id,op,4,ref value,IntPtr.Zero));
        if (Read(h,id,op)!=value) throw new Exception("Ignored request or competing vote");
    }
}
"@
function Read-LabWifi {
    $reader = [LabWifi]::Open()
    try { [LabWifi]::State($reader,$id) } finally { [LabWifi]::Close($reader) }
}
Read-LabWifi
```

Require `1,0` in both windows. In window A first exercise explicit undo. While paused use `Read-LabWifi` in B. Expect `0,1`, followed by `1,0` after releasing. If either set fails, record which one. Do not claim success on unchanged readback.

```powershell
if ((Read-LabWifi) -ne '1,0') { throw 'Competing client or nonstandard original.' }
$h = [LabWifi]::Open()
try {
    [LabWifi]::Set($h,$id,3,1)
    [LabWifi]::State($h,$id)
    [LabWifi]::Set($h,$id,2,0)
    [LabWifi]::State($h,$id)
    Read-Host 'Check B now, then press Enter to release both requests'
} finally {
    try { [LabWifi]::Set($h,$id,2,1) }
    finally { try { [LabWifi]::Set($h,$id,3,0) } finally { [LabWifi]::Close($h) } }
}
Read-LabWifi
```

For **close alone**, with explicit approval for possible residual state until disconnect, test streaming and background separately. Run in A first with `3,1`, then with `2,0` only after both windows again read `1,0`. In B read during the pause, immediately after close and again after ten seconds. Record both values each time. Releasing a new client's vote cannot reliably undo another client's vote.

```powershell
$op = 3
$value = 1
if ((Read-LabWifi) -ne '1,0') { throw 'Stop and investigate the original.' }
$h = [LabWifi]::Open()
try {
    [LabWifi]::Set($h,$id,$op,$value)
    Read-Host 'Check B, then press Enter to close A handle without explicit release'
} finally { [LabWifi]::Close($h) }
Read-LabWifi
```

For process death use only a disposable shell A with no other jobs. Obtain its ID with `$PID`. Repeat the paused check. With separate consent, in B substitute the verified A PID in `Stop-Process -Id 12345 -Force` while A is paused. Recheck both values. If a vote remains, do not start another trial. With separate consent for a brief outage, on the lab PC only, confirm the exact saved profile name with `netsh wlan show profiles`, then run the following, substituting the actual alias and profile. This drops the connection. The second command restores the existing saved connection. Never forget the network or change the profile.

```powershell
netsh wlan disconnect interface="Wi-Fi"
netsh wlan connect name="LabProfile" interface="Wi-Fi"
Start-Sleep -Seconds 10
Read-LabWifi
```

Require `1,0` after reconnection. If readback still differs, investigate other clients or the driver. Leave Scan blocker unavailable on unsupported hardware. Repeat the lifetime checks on each supported driver. Check ACM completions against an independent trace or WLAN events where available. Driver-initiated radio scans may be invisible to Windows.

## Consent-only lab C — combined release check

Use a dedicated machine with matching installed service and integrated frontend, a clean journal and explicit approval for the selected HTTPS budget, representative frame capture and temporary changes. The installed UI and service must match. Do not invoke a worker by hand or bypass its pipe checks.

1. In an elevated observation shell run the following before starting, during B and after each restore. Check verified policy absence, original Wi-Fi values from B above and no outstanding temporary entries. The journal is protected and can be briefly busy.
```powershell
$recovery = Join-Path $env:ProgramFiles 'LowerPING\Recovery'
Get-Service LowerPINGRecovery
Get-ChildItem -LiteralPath $recovery
Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object { $_.Name -like 'LowerPING-*' } | Format-List *
$journal = Join-Path $recovery 'transactions.json'
if (Test-Path -LiteralPath $journal) { Get-Content -LiteralPath $journal -Raw | ConvertFrom-Json | Select-Object Schema,Qos,Policies,Scan,Pending }
```
2. Decline UAC and verify zero effects. Accept an approved run. Cancel during the original, after the first policy, during each B and while keeping. Open the selected app during B. Verify restoration and refusal to keep. Repeat with Ethernet and missing or short scan evidence. Confirm no new-mode writes under an old service on a separate test image.
3. On a genuine improved run, keep, start the game, restore one kind, then close the app. Repeat with a voluntary route change and a worker termination. Identify the unique lab worker with `Get-CimInstance Win32_Process -Filter "Name='LowerPING.exe'" | Select-Object ProcessId,CommandLine` and confirm its command line contains `--worker` and `boost`. Never terminate the service. Only with explicit approval use `Stop-Process -Id 12345 -Force` with that verified worker PID. Allow at least two 10-second service intervals plus management call time and repeat the observations. Check a separately approved normal Windows restart as well.
4. On an unfinished journal only, after checking that no unrelated retained NIC setting would be selected, use `& "$env:ProgramFiles\LowerPING\LowerPING.exe" --recover` in the elevated shell. It can also restore an older NIC experiment when temporary work is absent. A conflicting rule must stay for manual review. Never clear the journal to make a check pass.
