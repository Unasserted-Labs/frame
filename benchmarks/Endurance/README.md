# FRAME endurance runs

The test app opens real local pages through the public desktop API. A separate Python process drives it, watches the dispatcher, samples the process tree and writes results even when the host exits early. Neither component ships with FRAME.

Use a dedicated, awake desktop with .NET 10, the platform [build prerequisites](../../README.md#build) and Python 3.10+. Keep other load low and record the OS, engine version and commit with results. Windows uses `Endurance.exe`. On a headless Linux machine put `xvfb-run -a` before each Python invocation that launches the app.

```sh
python -m pip install psutil==7.2.2
dotnet build benchmarks/Endurance -c Release
python benchmarks/endurance.py benchmarks/Endurance/bin/Release/net10.0/Endurance
python benchmarks/endurance.py benchmarks/Endurance/bin/Release/net10.0/Endurance --profile shift --scenario active --output artifacts/active-shift
```

Each invocation needs a new output directory. The default is a timestamped folder under `artifacts`. CI runs the short profile on each platform, selects an additional 8 MiB pressure run on Linux and uploads `frame-endurance-<OS>`. Run `python -m unittest discover -s benchmarks -p "test_endurance*.py"` to check the controller without a GUI.

## Coverage

| Scenario | What must keep working | Smoke | Shift |
| --- | --- | ---: | ---: |
| idle | Background dispatcher and heartbeat with no window | 5 s | 8 h |
| active | Host event, textarea edit, typed save, checked response and confirmation | 5 s | 8 h |
| dashboard | Ordered live meter updates with verified values | 5 s | 8 h |
| multi | Four simultaneous editors with independent sequence numbers | 5 s | 8 h |
| lifecycle | Open a usable page, close it, confirm destruction and reuse the ID | 3 | 1,000 |
| renderer | Kill one isolated child renderer, observe its failure, restore confirmed state and make another edit | 2 | 100 |
| pressure | Active editor under a separately requested external memory ramp | 12 s | 8 h |

`--scenario all` (default) runs the first six sequentially in separate processes with temporary profiles. A full shift series takes **at least 32 hours**. Select a workload for a single workday. Override seconds per timed workload with `--duration`, lifetime iterations with `--cycles` and interruptions with `--faults`. The renderer test targets only verified WebKitGTK or WebView2 descendants of the child started by this invocation. macOS can place WKWebView services outside that tree. The series reports this check as skipped on macOS and requesting it directly returns an error.

Pressure always needs an explicit scenario and budget. For example, run a short controlled ramp on an isolated machine with spare memory.

```sh
python benchmarks/endurance.py benchmarks/Endurance/bin/Release/net10.0/Endurance --scenario pressure --pressure-mib 128 --duration 60
```

The controller touches anonymous pages progressively for half the run, holds through the third quarter and releases for the last quarter. It checks for further successful edits after release. The maximum is 1,024 MiB. The controller stops if the requested step would exceed one quarter of observed available memory including existing allocations or leave less than 1,024 MiB available. Host counters may exceed container limits. Use an isolated desktop with known headroom. This checks response to a bounded allocation and does not force an out-of-memory event.

## Interpreting results

- Each scenario writes flushed NDJSON with elapsed times, bridge latency samples, cumulative confirmed round trips and detected losses. `summary.json` updates after each scenario. A killed runner can leave an incomplete series. Require every expected result and inspect skips.
- Timers target ten updates per second per view with one update in flight. Acknowledgment requires an actual DOM change and a typed reply verified by the page. Counts exclude unfinished work at teardown or a deliberately injected crash. The next renderer starts from the last host-confirmed revision. Input is synthetic. The test does not measure keyboard-to-paint latency.
- Every timed view must advance beyond its startup edit. A view gets 15 seconds to make progress. The controller allows 30 seconds per expected event by default (`--timeout`). Heartbeats cannot extend a missing close, failure or recovery. Wrong sequences, bad payloads, missing latency samples, unexpected exits, hangs and failed shutdown return a nonzero exit status. Recovery time runs from interruption through the next confirmed edit. Latencies are in milliseconds, rounded up to 0.1 ms for percentiles.
- Samples include the host and its current descendants. Linux uses PSS, Windows private bytes and macOS RSS, expressed in MiB. RSS can count shared pages repeatedly. Reparented helpers and external OS services are outside the measurement. Missing counters are null. Linux also records host-wide OOM kill counts when available. A simultaneous increase cannot identify a specific victim. CPU uses 100% per core and requires the same processes at both ends of an interval. Very short intervals are sensitive to OS timer resolution. Handles count file descriptors on Unix.
- Resource trends use the first and last 20 valid observations, reduced to keep windows disjoint on short runs. Lifecycle trends sample 200 ms after close. Renderer trends sample after recovery. Timed runs start measuring after readiness. `--max-growth-mib` optionally fails if the last median minus the first exceeds the chosen limit or if two readings are unavailable. Choose a budget from repeated runs on comparable hardware. Warmup and caches affect growth, so inspect the time series before diagnosing a leak.
