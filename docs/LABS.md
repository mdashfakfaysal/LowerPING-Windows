# Tests and Routes

These diagnostic tools do not modify network settings. In demo mode they use local, synthetic replies. In a regular session open Tests or Routes, review the destination and press the corresponding action. Only use destinations you are authorized to test.

## Quick test

Choose both directions, download only or upload only. Live tests require your own authorized HTTPS endpoint. Home Boost works without a transfer service. For a custom endpoint, use an HTTPS GET that can return test data and an HTTPS POST that accepts binary payloads with a response of at most 4 KiB. Avoid secrets in URLs. The endpoint sees your IP address. See [endpoint distribution review](LOAD_ENDPOINTS.md).

Each enabled direction has its own 16–256 MiB payload limit including warm-up. The default is 128 MiB each. Changing a direction, transfer service, URL or budget clears consent. Network overhead and any data the server sends beyond what the client consumes are outside these limits. This test can saturate your connection. Do not use a metered connection unless you understand that cost.

Idle and each selected phase have 40 probes at a nominal 200 ms interval. The second direction waits for the first. A poor idle sample prevents transfers. A paced test cannot rule out bufferbloat at full speed. The result includes p95, p99, jitter and missing replies where available. Very short samples are noisy, particularly p99. Repeat under comparable conditions. HTTP 429 stops further directions. Cancel is available on both pages while running. Protected sessions block testing and a detected protected game stops the load test.

## Other tools

- Adapter reads the currently routed interface, cumulative counters and available cached Wi-Fi data. Wi-Fi details may require location permission. A visible neighbor is not proof of contention.
- Compare A/B keeps a baseline in memory. Manually change one condition such as USB position, Wi-Fi band or cable. Use the same public target and repeat after manually returning to your original setup.
- DNS measures lookups using the Windows cache, configured DNS and optional resolver. A faster lookup need not lower established game latency.
- Router SQM is a local calculator. Enter measured, unconstrained rates and a headroom percentage. No router changes are applied.
- Compare servers runs 24 probes per address in parallel across targets. Choose the region in your game manually. Trace hops uses at most 24 ICMP hops. Path MTU uses bounded IPv4 probes. Missing replies may indicate filtering.
- Faster route explains why no relay is available. LowerPING does not claim a tunnel, enforce matchmaking or infer geography from ICMP timing.

## Offline review

The app smoke test exercises single and dual direction plans, invalid HTTPS endpoints and budget limits without generating traffic. In demo mode open each tab, change a limit after checking consent, cancel a test, repeat and inspect History. Verify a desktop and phone-width window. Live data transfer, protected-game detection on actual games and real hardware efficacy require separate validation.
