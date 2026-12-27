# LowerPING

A Windows 11 x64 latency diagnostic and tuning lab for Wi-Fi and Ethernet. Find out when ping rises, compare your router with a public target, and test a specific change before keeping it.

**Windows 11 x64 · MIT · 0.1.3 beta 3 · unsigned**

[Download the Windows beta](https://github.com/mdashfakfaysal/LowerPING-Windows/releases/tag/v0.1.3-beta.3) · [What we measured](IMPLEMENTATION_STATUS.md) · [Report an issue](https://github.com/mdashfakfaysal/LowerPING-Windows/issues)

![Home screen with simulated data](docs/images/home.png)

## Start here

1. **Just looking?** Extract the entire portable ZIP and run `LowerPING.exe`. Choose **Check link** for a short diagnosis or **Start measuring** to record spikes. **Explore Demo.cmd** runs offline with sample data.
2. **Want to try Wi-Fi Boost?** Install the MSI. It adds a recovery service and needs Windows administrator approval. From Home, click **Boost** and review the prompt. Finish calls and games before starting.
3. **Read the result.** LowerPING checks the router and your selected public target. It compares normal Wi-Fi with background scans paused, twice. Allow about five minutes. If Windows reports no scans or the evidence is weak, it stops early. A repeatable improvement can stay active until you choose **Turn Boost off** or exit. Roaming may be slower while active.
4. **On Ethernet?** Use **Check link** and **Tweaks → All tools** to inspect your adapter. No automatic driver or router changes are made.

Boost is experimental. Our TP-Link check suppressed scan notifications and restored the original settings twice. It did not consistently reduce ping. Comparing different server addresses can help you choose where to play, but it cannot change a game's route or matchmaking.

## Explore

| Screen | What you can do |
| --- | --- |
| Home | Compare gateway and public ping, open a targeted test and review Boost results |
| Tweaks | Search [14 additional tools](docs/TOOLKIT.md), inspect driver properties, compare USB placement or test an eligible change |
| Routes | Compare IP targets, trace hops and check path MTU |
| Replay | Scrub 1, 5 or 15 minutes of readings and jump between spikes |
| Tests | Compare idle, download and upload delay, inspect adapters, time DNS and calculate router shaping rates |
| Games | Set up a session or a trial with an application, uplink, authorized endpoint and frame capture |
| History | Review, clear and export activity, repair interrupted changes or undo a saved driver choice |
| Settings | Choose appearance, public reference, driver profile and local retention |

Press **Ctrl+K** to find a tool. **Ctrl+1** through **Ctrl+8** follow the sidebar. [Diagnostic guide](docs/LABS.md) · [Privacy](PRIVACY.md) · [Limitations](LIMITATIONS.md)

## Before allowing changes

The MSI installs an automatic recovery service. It requires administrator approval. Installing an upgrade can restore previous settings through the prior version's uninstall routine. Check for outstanding changes before updating.

- **Quick test** may saturate the connection. Review destination and data limits. A paced run cannot rule out queueing at higher rates. Supply your own authorized HTTPS endpoint.
- **Automatic Wi-Fi Boost** uses small ping probes. It needs no upload server, speed estimate or frame capture. **Advanced tests** require a separately approved upload budget and representative frame evidence. Game lane also needs verified local calibration. [Lab prerequisites](docs/TWEAKS.md)
- **Per-app upload limits** are temporary original/capped/restored trials. **Driver trials** can interrupt the link and automatically retain a verified winner. Review the exact changes, prerequisites and transfer budget before granting consent. The History screen distinguishes pending repair from undoing a saved change. [Recovery](RECOVERY.md)
- Power plans, Windows delivery settings and router controls are guided. No relay service, forced matchmaking, registry ACK changes or vendor adaptivity overrides are included.

## Build

Use Windows x64 and the .NET SDK in `global.json`. Keep the published runtime files next to the executable.

```powershell
dotnet run --project tests/LowerPING.Tests.csproj -c Release
./build.ps1
./artifacts/app/LowerPING.exe --ui-smoke
./artifacts/app/LowerPING.exe --demo --smoke --shots artifacts/shots
```

The [MIT license](LICENSE) covers LowerPING. See [third-party notices](THIRD-PARTY-NOTICES.txt) for dependencies.

The standard suite includes Windows inventory and a short ICMP check. The optional HTTPS load test requires separate consent. See [verification](IMPLEMENTATION_STATUS.md), [testing](TESTING.md) and [security](SECURITY.md).
