# LowerPING 0.1.3 beta 3 verification

This is a Windows 11 x64 diagnostic beta. Boost is experimental. The packages are unsigned.

## TP-Link USB Wi-Fi

A hardware harness exercised the installed beta 2 Core WLAN lease and explicit rollback on an active TP-Link USB Wi-Fi adapter. It alternated normal settings and temporary scan suppression in four 75-second windows, with small ping probes to the router and 1.1.1.1. No load generator ran. This was a mechanism check, separate from the new automatic user interface.

| Window | Windows scan completions | Router p95 | Public p95 | Public replies |
| --- | ---: | ---: | ---: | ---: |
| Normal 1 | 1 | 3.26 ms | 15.64 ms | 294/295 |
| Paused 1 | 0 | 6.63 ms | 16.25 ms | 292/295 |
| Normal 2 | 1 | 3.99 ms | 16.34 ms | 288/292 |
| Paused 2 | 0 | 4.64 ms | 15.84 ms | 291/295 |

**No consistent latency benefit.** Slow public replies went up 0.61 ms in the first pair and down 0.50 ms in the second. Router p95 rose in both pairs. The original settings returned after each trial, with independent readback after ten more seconds, no connection change and an empty test journal. Windows notifications cannot establish every radio scan. Nine vendor properties yielded zero supported driver alternatives.

## Diagnostic speed

On the same connection we timed two runs per implementation, in old/new/new/old order, using 24 probes each to 1.1.1.1, 8.8.8.8 and 9.9.9.9. The older sequence took 10.67 and 10.55 seconds. The parallel comparison took 6.65 and 6.63 seconds. Replies varied from 68 to 71 out of 72. The measured time saving applies to this diagnostic workload only. Timing, pacing and target availability vary.

## Verification coverage

- 32/32 local Release groups passed. Automatic Wi-Fi tests cover a session win, no gain, regressions, drift, loss, missing scans, competing traffic, insufficient time, game start, missing counters, route change, continued scans, cancellation and invalid requests. The simulated winner was applied and restored.
- Live-mode UI smoke and offline demo checks cover eight screens, two themes, three window sizes, search, protected sessions and simulated Boost, Stop and Restore. Demo figures are synthetic.
- Earlier Windows checks verified upgrades through beta 2, an automatic service, matching service marker and clean journal. Two isolated 4 Mbps policies for nonexistent applications were removed. Windows returned protocol 0 and profile 7. Regression tests cover these values and conflicting edits. No traffic was throttled in that check.
- Developer tests include simulated recovery after interruption. A physical crash, reboot, fresh installation, uninstall, competing policy edits on real hardware, a full automatic Boost winner and rollback on a second PC remain unverified.

## Further testing

Use a disposable Windows system for interruption and uninstall checks. Test Ethernet and a second Wi-Fi driver. Follow the [Game lane lab](docs/TWEAKS.md) with an authorized LAN peer before creating a calibration record. Actual cap enforcement, representative frame timing, gaming performance, loaded latency, assistive technology and high-DPI hardware still need validation.
