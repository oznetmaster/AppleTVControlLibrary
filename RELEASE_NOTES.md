# AppleTVControlLibrary 2.2.9

This patch improves Companion Link fault handling and asynchronous AirPlay MRP delivery.

- Record the first terminal Companion connection fault atomically and raise the fault notification outside the receive lock, so subscribers can re-enter safely.
- Serialize AirPlay MRP encryption and socket writes through one asynchronous queue. Await each send, preserve ordering, and fail subsequent queued writes after a terminal socket error.
- Update the desktop sample applications and credential-file tests to System.Text.Json 10.0.16 to address [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) and [CVE-2026-136570](https://github.com/advisories/GHSA-mr7c-36pq-2g89). The protocol libraries have no JSON dependency.
- Publish matching portable PDB symbol packages for the three binary packages.

## Validation

- 1,040 offline workstation cases passed across Debug and Release on .NET Framework 4.7.2 and .NET 10, with no failures or skips. Each configuration and framework passed 116 Companion, 88 MRP and 56 HAP cases. New regressions cover first-fault ownership, re-entrant notification and encrypted loopback write order.
- The originating integration's local-source build connected twice to a live Apple TV MRP session, reported control readiness and navigation dispatch, and returned to the Apple TV source after source switching. Visual playback and navigation confirmation were not available. A separate processor suite was not repeated for this release.

See [the changelog](https://github.com/oznetmaster/AppleTVControlLibrary/blob/v2.2.9/CHANGELOG.md) and [validation provenance](https://github.com/oznetmaster/AppleTVControlLibrary/blob/v2.2.9/release-validation/v2.2.9.json).
