# Tweaks and comparison tools

Use **Tweaks → All tools**. Filter by Apps, Wi-Fi, Ethernet or Internet. The search also recognizes keywords such as RSS and selective suspend. Expand a row for its controls and limitations.

## What each control does

| Control | Effect |
| --- | --- |
| Limit a background upload | Calculates a candidate cap from an upload rate you supply. In the separate app traffic window, start monitoring, choose the background process, enter the value and consent to a temporary trial. No automatic cap. |
| Download brake, Stop update sharing | Open Delivery Optimization for a manual comparison. Launcher and sync changes stay in their own apps. |
| Faster route, Closer server | Open Routes for direct measurements. No relay, traffic steering, firewall or matchmaking changes. |
| Better Wi-Fi network, Cable and link check | Measure one to three samples around manual changes. Restore the original network, cable or USB placement yourself. |
| Signal and roaming | Read the current association and cached co-channel count. A separate 60-second watch counts completed roaming events on the starting adapter. No active scan. Windows permissions and driver support vary. |
| Radio always awake, Wi-Fi priority tag | Guided power and router checks. Look for documented adapter properties under Driver fields. No WMM, DSCP or power-plan change here. |
| Driver fields, Ethernet tuning bench | Read the routed driver and show current values and potential alternatives under the selected tuning goal. Inspect again after changing the goal or connection. Open adapter trials to select and test an eligible property. |
| Router queue guide | Open Tests to study loaded delay. |
| Instant TCP replies | Explains the exclusion. No registry changes. |

## Interpreting a comparison

Each run sends 20 pairs of ICMP probes to the current gateway and selected public target. Unanswered probes remain visible. Comparisons require the same adapter and target, complete replies, stable routes and link evidence within each run. A Wi-Fi run also needs association details, sufficiently stable rates, and a working notification watcher. The trial can show a different band or access point between runs. Both can be valid comparisons.

Negative deltas mean the later sample had a lower p95 than A. Small samples can miss spikes. Treat these as clues and repeat under similar load. No result can automatically keep a tweak. Link rates are negotiated speeds. They do not measure Internet throughput. Cached access point counts do not measure airtime utilization.

Demo mode uses fixtures, uses simulated advanced controls, keeps Windows settings closed and starts no real probes. The demo matrix includes an example USB adapter with no eligible properties and a separate sample Ethernet adapter. Live behavior and settings availability require hardware verification.
