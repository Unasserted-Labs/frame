# Starting point and evaluation protocol

On December 22, 2026 the default branch had no commits. The application bases below were open cumulative PRs. Neither was merged for this experiment.

| App | Source | Passing checks and artifact sizes in bytes |
|---|---|---|
| ATLAS | [#34](https://github.com/Unasserted-Labs/atlas/pull/34) 5a2245729ce9c90d8c91743cb705cb12c73102cb | [verify](https://github.com/Unasserted-Labs/atlas/actions/runs/50985138900), [packages](https://github.com/Unasserted-Labs/atlas/actions/runs/50985138912) desktop Linux 236202724, Windows 257288254. Standalone Linux 112595036, Windows 95561265 |
| DISPATCH | [#8](https://github.com/Unasserted-Labs/dispatch/pull/8) 9e7a718cd01ab4faba75ea8702a9f402abcc3b4d over #7 8782e6f4acbf9144cb946049a087ef6d672df91c | [verify and packages](https://github.com/Unasserted-Labs/dispatch/actions/runs/50992199096) Linux 55160895, Windows 56147049, macOS arm64 53468811 |

The amounts above are GitHub artifact archive sizes, including wrapping. Do not infer runtime cost from these. Local .NET 10.0.405 validation at the ATLAS base passed 92 API tests, five portable tests, five scripted handoffs and five Electron unit tests. DISPATCH built with its embedded UI. The editor sandbox blocks Unix sockets, including Chromium process singleton creation. Run real desktop comparisons in Actions.

## Why these boundaries

ATLAS Electron uses an isolated preload and a lifetime pipe to a private ASP.NET process. Generated MCP and Codex commands depend on the executable location. Keep a separate headless executable usable without any GUI libraries. DISPATCH owns its mail worker and tray independently of disposable renderer children. The one-time pairing URL travels on private stdin. Keep that boundary until a repeated window benchmark demonstrates a better trade-off.

For comparisons build both revisions on the same Linux runner with the same SDK, Release, x64, same self-contained policy, clean profiles and no external accounts. Include descendants. Record startup and last close separately from interactive readiness, stable CPU and resident memory. Keep Git and the OS web engine separate from FRAME cost. Record releases, environment, raw samples and failures. Never compare timings across unrelated runners.

## Provider audit

* [Photino.NET](https://github.com/tryphotino/photino.NET) 4.0.16 and [native](https://github.com/tryphotino/photino.Native) 4.0.22 are the original release line. Do not rely on scoped registrations in [debug](https://github.com/tryphotino/photino.NET/tree/debug).
* [PhotinoX](https://github.com/ivanvoyager/PhotinoX/tree/c1a674e60592d7f5d7a340c69333328d1a87701c) and [native](https://github.com/ivanvoyager/PhotinoX.Native/tree/7ebf8777857f64cd2c88e6321cdc4a6c5c473853) 5.7.0 ship together via NuGet under Apache-2.0. The managed package still uses the Photino.NET namespace. Both packages must be pinned, since the upstream dependency permits later native versions. The application owns a dispatcher, synchronization context, shutdown mode and collection of windows. Menus, notifications and dialogs are distinct from a tray. Popups are suppressed and reported. NavigationStarting can cancel. Linux reports the top WebView URI even for subframe messages. Windows reports WebView2 source and macOS uses frameInfo. Do not infer sender privilege solely from an event URI.
* [InfiniFrame](https://github.com/InfiniLore/InfiniFrame) and its [migration guide](https://docs.infiniframe.dev/migration/photino-breaking-changes) illustrate explicit native memory ownership, per-feature capabilities, separate transport and origin policy, versioned envelopes and test vectors. FRAME leaves native string ownership with the existing binding, exposes managed values only and keeps a narrow transport. A second provider would need to pass the same behavioral tests.
