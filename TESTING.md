# Windows verification

Build the clean checkout using the SDK selected by global.json. Use PowerShell on Windows 11 x64. These commands do not install a service or change an adapter.

```powershell
dotnet run --project tests/LowerPING.Tests.csproj -c Release
./build.ps1
$app = (Resolve-Path artifacts/app/LowerPING.exe).Path
foreach ($mode in @('--ui-smoke', '--demo --smoke --shots artifacts/shots')) {
    $check = Start-Process -FilePath $app -ArgumentList $mode -PassThru -WindowStyle Hidden -Wait
    if ($check.ExitCode -ne 0) { throw "UI verification failed ($mode)" }
}
```

The default suite reads adapter information, runs local and reference ICMP checks and samples performance counters. No load test runs by default. To isolate simulated Boost logic run `dotnet run --project tests/LowerPING.Tests.csproj -c Release -- --tweak-fakes`.

The published app accepts `--demo` and `--demo --tools` for offline exploration. Use Ctrl+K to open a tool by name. Compare both themes and review the generated screenshots. Try a protected game session, failed and cancelled tests, Keep and Undo. Verify that the demo label remains present and no external action runs. The portable live app should offer Check link on Home and clearly state why settings changes require installation.

## Short TP-Link rollback check

Use an ordinary terminal on an approved, connected Wi-Fi test device. End calls, streaming and games first. Check the active adapter GUID locally. The read-only command requires background scanning on and streaming mode off. The second command changes Windows WLAN requests and requires separate permission. Run it only if the read-only check passed. Keep the process open until the final check finishes.

```powershell
$id = (Get-NetAdapter -Name 'Wi-Fi' -ErrorAction Stop).InterfaceGuid
$test = 'tests/bin/Release/net10.0-windows/LowerPING.Tests.dll'
dotnet $test --wifi-readback $id
```

```powershell
dotnet $test --wifi-rollback $id --apply-and-restore
```

The second command uses the same lease and WLAN implementation as Boost. It checks the route and association, records intent, applies both requests for approximately 1.25 seconds, verifies the state through independent handles, explicitly restores it and repeats the check after ten seconds. The test journal is isolated from the system service. If verification fails, preserve the diagnostic path and stop testing. Do not use this test to simulate a crash. Passing it says nothing about loaded latency or actual radio scans.

## Separate hardware validation

Only perform these checks with explicit permission. On a disposable Windows 11 machine, record the starting adapter and policy state before MSI installation. Verify the automatic service, Start menu and installed `--ui-smoke`. Test declined UAC and the authorized [worker lab sequence](docs/TWEAKS.md) on both Wi-Fi and Ethernet. Confirm the original values and journal after interruption, rollback, restart and uninstall. Record any unavailable evidence as inconclusive. Avoid real traffic experiments on an active game, call or metered link.

Quick test allows 16 to 256 MiB per selected direction. Review the provider, budget and consent in the UI. The optional test harness flag `--live-load [MiB]` starts real HTTPS transfers and requires separate approval. Never infer line saturation from a paced test.
