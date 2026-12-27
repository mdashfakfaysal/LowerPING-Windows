# HTTPS load endpoints for a public Windows app

Reviewed 27 December 2026. No bandwidth test was run for this review.

**Release recommendation.** Treat anonymous commercial use of Cloudflare's hosted endpoints as **unconfirmed**. Before distributing LowerPING with this integration, get written confirmation covering both the free and paid tiers, expected regions, requests per test, concurrency, byte limits, peak volume, privacy disclosures and cost. Ask whether Cloudflare requires its account-based Network Quality integration. The current client has no token service. The public desktop app requires a custom HTTPS server. The separate developer harness retains an opt-in test preset.

## What the sources say

### Cloudflare

- The [Website and Online Services Terms](https://www.cloudflare.com/policies/terms/) cover public services available without a subscription or account, with separate treatment for contracted products. Sections 4, 6 and 7 address availability, materials and prohibited use. Cloudflare can limit or suspend service. Users must respect documentation and API limits and avoid overburdening infrastructure.
- The [speedtest client](https://github.com/cloudflare/speedtest) lists defaults for GET `/__down` and POST `/__up` on `speed.cloudflare.com`. The [MIT license](https://github.com/cloudflare/speedtest/blob/main/LICENSE) permits commercial distribution of the software subject to notice requirements.
- The [Network Quality API](https://developers.cloudflare.com/network-quality/) is in private beta. Its [measurement endpoint reference](https://developers.cloudflare.com/network-quality/reference/measurement-endpoints/) names those very hosts and paths, instructs clients to send an authorization token on each request and specifies byte reservations. The [getting started guide](https://developers.cloudflare.com/network-quality/get-started/) describes account access and server-side issuance. [Limits](https://developers.cloudflare.com/network-quality/platform/limits/) apply. I found no published per-test price or guaranteed anonymous commercial quota in these sources.
- The [Speed Test privacy notice](https://speed.cloudflare.com/) says Cloudflare receives the IP, derives country, city and ISP network number (ASN), truncates IPv4 to /24 and IPv6 to /48 and shares anonymized measurements with partners without the IP. Cloudflare [describes publication](https://blog.cloudflare.com/how-does-cloudflares-speed-test-really-work/) of anonymized Speed Test results through M-Lab and Radar. These disclosures describe Cloudflare's test. They do not establish a retention period for raw HTTP logs or whether a third-party GET/POST alone creates a published measurement.

### Measurement Lab (M-Lab)

- The [developer guide](https://www.measurementlab.net/develop/) expressly welcomes commercial and closed-source clients subject to the acceptable use policy, informed consent, policy links and platform limits. It describes a limit of 40 tests per client per day and a 204 response when limited. The guide lists no per-test fee. Check current limits and coordinate volume before rollout.
- [NDT](https://www.measurementlab.net/tests/ndt/) is a defined measurement protocol. The [privacy policy](https://www.measurementlab.net/privacy/) describes indefinite retention and public release of experiment data including the public IP address, time and measurements. Server results are public under CC0. There is no private-results opt-out for individual tests. The developer guide distinguishes additional client measurements, which can stay local.

### Self-hosting

- Hosting, acceptable use, privacy and transfer terms depend on the provider and contract. For example, [EC2 on-demand pricing](https://aws.amazon.com/ec2/pricing/on-demand/) separates compute and Internet egress and describes an aggregated free allowance. Check that the provider permits deliberate bandwidth testing and price each region.
- For capacity planning, 10,000 downloads of 256 MiB each mean about 2.44 TiB of outbound payload before protocol overhead. Uploads are chiefly inbound. Include instance capacity, abuse prevention, monitoring and operations.

## How this applies to LowerPING

| Option | Permission and cost assessment | What to tell the user |
| --- | --- | --- |
| Current Cloudflare HTTPS requests | The client license alone gives no hosted-service entitlement. I found neither a blanket ban on paid apps nor an explicit grant for this anonymous use. The token instructions are specific to Network Quality. A working request cannot settle applicability or pricing. | The host sees the source IP and traffic. LowerPING sends synthetic bytes and does not post its ICMP results. Avoid promising anonymity or a particular server log lifetime. |
| M-Lab | A clearer commercial path with public infrastructure and no per-test fee identified. Implement NDT, server discovery and consent, then validate the different workload and byte controls. Changing two URLs is insufficient. | Explain public IP, timestamp and results publication **before** consent. Offer a way to decline. |
| Own service | Pay for capacity and egress in exchange for control of geography, budgets and service policy. Validate that the server can sustain the intended rates. | The host and infrastructure providers can see source IP, time and request metadata. Minimize access logs, set deletion periods, discard synthetic bodies and document any downstream logs. Publication is a product choice subject to contract and law. |

For any provider, keep tests user-initiated, show the destination and maximum payload, honor rate limits and never silently fail over to another company.
