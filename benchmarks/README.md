# Desktop measurements

For eight-hour workloads, repeated window destruction, renderer recovery and bounded memory pressure, see [automated endurance runs](Endurance/README.md).

Run each pair on one otherwise idle Linux x64 machine with an isolated display. Install .NET 10 SDK, GTK 3, WebKitGTK 4.1, libnotify4, Python 3, Xvfb, xauth, openbox, x11-utils and xdotool. For tray actions install python-xlib 0.33. Run as a normal user. The XEmbed test owns the tray selection so never point it at your desktop.

```sh
dotnet publish samples/Background -c Release -r linux-x64 --self-contained false -o artifacts/runtime
xvfb-run -a python3 benchmarks/runtime.py artifacts/runtime/Background > runtime.ndjson
```

The first launch uses a fresh home and measures the UI loop at startup, then deliberately holds it idle for the no-window sample. Use open_ms for that first window. Only launches 1 and 2 start a window immediately and give a warm process-to-interaction time. A fresh profile does not flush the OS page cache. The first ping from the loaded local asset marks interaction. Interop times are 100 intervals between consecutive native handlers in a chain of 101 sequential ping/reply calls, including JS promise scheduling. A close is measured through the native Closed callback. Settled samples follow a one-second grace period and an idle interval. Look at trends over additional cycles before treating growth as a leak.

Set `FRAME_TRACE_STARTUP=1` on Windows or Linux to log native creation, mapping, navigation, commit, load completion and first message timings to stderr. Windows also records WebView2 environment and controller setup. Leave it unset for paired comparisons.

The distribution probe sums per-file gzip and raw bytes. The engine category includes FRAME plus the managed and RID-specific native provider and loader. Total also includes the apphost, sample, assets, metadata and symbols. The framework-dependent test excludes the shared .NET runtime, installed WebView and Git. Consumer archives include a self-contained runtime. ATLAS also carries Git.

## Application comparisons

Build each baseline revision and its migration using identical flags. Keep old and new outputs in separate directories. Run the following twice with the relevant executable and a distinct label, preserving stdout as NDJSON.

```sh
export APP=/absolute/path/to/AtlasDesktop LABEL=electron
xvfb-run -a -s "-screen 0 1600x1100x24" bash -c 'openbox & sleep 1; python3 benchmarks/bench_apps.py atlas "$APP" "$LABEL"'
export APP=/absolute/path/to/Dispatch LABEL=original
xvfb-run -a -s "-screen 0 1600x1100x24" bash -c 'openbox & sleep 1; python3 benchmarks/bench_apps.py dispatch "$APP" "$LABEL"'
```

Two launches per executable use the same temporary profile. First mapped window and HTTP health are separate observations. Neither proves React interactivity. The DISPATCH probe drives real tray clicks, focused expansion, window-manager close and tray exit. It checks the host after every close. Both probes require successful exit and a rebind of the server port. No real accounts, mailbox or outbound traffic are needed.

Each sample walks /proc parents and the root process group, including renderer and networking children. PSS apportions shared mappings, RSS double-counts them. Unreadable PSS is null. System daemons outside the tree are excluded. CPU is a percentage of one core over the recorded interval using user and kernel ticks including waited-for children. An unstable tree or negative delta yields null. Zero ticks in five seconds is below measurement resolution, not proof of zero work.

## First Linux observations

[Raw M9 samples](results/debian-x64.ndjson) are a development run with .NET SDK 10.0.405, runtime 10.0.16, WebKitGTK 2.54.3, PhotinoX 5.7.0 and Xvfb on Debian 13, using software rendering. The runner was shared and also building software. Subsequent CI artifacts measure the code in that CI revision.

| Measurement | Observation | Investigation target |
|---|---:|---:|
| Core, adapter and provider extracted | 838,832 bytes | <5 MB |
| Windowless PSS, fresh process | 54.7 MiB | <30 MB |
| Startup until background callback | 290 ms fresh, 286 / 322 ms warm | <150 ms |
| Warm launch through first JS command | 712 / 958 ms | <750 ms |
| Native handler interval, median of 500 | 0.460 ms | <1 ms |
| Visible idle CPU, median of 5 intervals | 0.20% of one core | <0.1% |
| Windowless idle before first open | 0 ticks in 5 s | inconclusive at 100 Hz |

The first process opened three windows in succession. PSS after closing each was 71.9, 96.0 and 95.0 MiB. There were two processes left after each close, compared with one before the first window. Closing a window did not recover all resources. This short series cannot distinguish caching from a leak. It supports retaining a process boundary for applications needing predictable reclamation. Median native close was 9.6 ms and median process shutdown 65.6 ms. The first window took 679 ms after the initial idle interval. No cold process-to-interaction claim is made from that delayed launch.

## Direct provider comparison

Build the same samples/Background project twice on one machine. The comparison job pins [dev.21](https://github.com/Unasserted-Labs/frame/tree/206b8f8b59b831ff92367165f5fe518bd7a496c2). Keep the same release, RID and framework-dependent settings. In an isolated Python environment, install psutil 7.2.2.

```sh
python benchmarks/compare.py /path/to/before/Background /path/to/after/Background --pairs 6 --cycles 2 --idle 0.5 > compare.ndjson
```

Use Background.exe on Windows or wrap the command in xvfb-run -a on headless Linux. The harness randomizes build order within each pair and separates the first profile launch from a second process using that directory. It waits for the JS interactive callback, checks 100 ping intervals, samples active and closed process trees and verifies exit. Cycle 1 reopens in an existing process. Windows reports private bytes and Linux reports PSS. The summary excludes unmatched observations. Review failures and unreadable counters before drawing conclusions.

Six balanced pairs are a smoke test. For performance decisions run at least 30 pairs on an idle machine and collect at least 100 opens for tail latency. Match GPU policy, engine version and power settings. The legacy tray benchmark includes two 60 ms pointer waits and polling for window visibility. For real application readiness timestamp the native command and the first successful interaction with populated data.

## Compact window retention

Each trial opens a native panel and a workspace. It dismisses the workspace and measures the time from a later open request through a JS acknowledgment after two animation frames. A zero retention period destroys the window immediately. At or after expiry the trial waits for the original window's Closed event before timing a fresh view. Inspect hidden_ms and closed_ms for timer delay. The panel keeps the process alive throughout the trial.

```sh
dotnet publish samples/Compact -c Release --self-contained false -o artifacts/compact
python benchmarks/retention.py artifacts/compact/Compact --retentions 0 5 30 --delays 1 5 15 60 -n 3 > retention.ndjson
```

Use Compact.exe on Windows. Each row records real elapsed time, so the full matrix takes at least 12 minutes. CI runs three repeats each of immediate destruction, expiry at one second and retention for five seconds with a one-second delay. The p95 in a three-trial group is just its slowest trial. This workload isolates reopening and omits account and mailbox work.

## First launch on a new runner

Run `compare.py` with `--trace --first baseline` on one clean runner and `--trace --first candidate` on another. CI runs both orders for each OS. The first launch is pair 0, fresh profile, order 0, cycle 0. Report it separately and keep it in the overall results. Changing the profile folder cannot restore a cold machine.

The native rows carry cumulative markers from the corresponding open. On Windows compare controller-ready, navigation, document-check, document-checked, commit (ContentLoading) and first-message. The document check measures the local allowlist callback. The remaining gap may include other work. There are no URLs, credentials or raw stderr in those records. On Linux the background probe checks both builds for WebKitGTK or JavaScriptCore before the first open and rejects an eager candidate. The time for that probe is included in launch_to_ready_ms and recorded separately. Use the default untraced mode to estimate instrumentation overhead. Two machines per OS establish ordering coverage only. Repeat on independent desktops before drawing conclusions about first-launch percentiles.

### macOS startup investigation

With tracing enabled, AppKit window zero reports elapsed time from native loop entry through application creation, menu installation and the startup callback. Each WKWebView reports its own elapsed times from the start of the native open call. Subtract adjacent markers from the **same clock** to investigate a gap. For example, compare `requested` with `mapped` for window placement and presentation, `navigation` with `commit` for navigation progress, and `finished` with `first-message` for bridge startup. Some callbacks may interleave. These are host observations, and the WebKit work and window display can overlap.

Run `python benchmarks/check_macos.py artifacts/compare.ndjson` to require all candidate markers. The primary run retains the two-cycle workload. Two additional single-cycle runs after that comparison provide untraced launch controls, with shorter idle samples. Compare launch times within each run. Keep their memory samples and first launches separate from the primary run.

- `dev10.ndjson` compares the build before the reported slowdown (`14c139e`) with the current build on the same runner.
- `identical.ndjson` launches the same current executable in both slots to estimate run-to-run variation. It cannot recreate a cold machine.

On Windows, set `FRAME_FLYOUT_RESULTS` to an absolute output filename before running the test suite. The native flyout test writes one initial activation and 100 repeat cycles to NDJSON. It dispatches a synthetic keyboard selection to the real tray thread without registering with Explorer. Time ends when the synchronous redraw returns. Private bytes and GDI/USER handles belong to the whole test process after each close. These figures exclude shell input delivery and compositor presentation.

## Repeated window lifetime

Run `python benchmarks/soak.py path/to/Background --cycles 100` with a published Background executable, Python 3.10+ and psutil. Each cycle opens a fresh browser view, waits for the page's command and 100 interop intervals, closes it, and samples the surviving process tree. The final row compares median settled memory in the first and last five cycles. An unreadable or unstable tree is omitted from those medians. Inspect raw samples and workload effects before drawing leak conclusions. The default is 30 cycles. The sample's explicit soak mode has a 24-hour safety deadline.

The dev.22 workflow compares against native dev.21 at `206b8f8` with the same launch harness on Windows, macOS and Linux. Both builds use ephemeral storage by default. A reused profile denotes the directory, not persistent website data. On macOS the hosted runners deny access to unique memory. Record RSS for the host and its visible children. Shared pages can count more than once and WebKit services owned by the OS can be outside this process tree. Check the first launch separately. Windows private bytes, macOS RSS and Linux PSS are different counters.
