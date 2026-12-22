# Desktop measurements

Run each pair on one otherwise idle Linux x64 machine with an isolated display. Install .NET 10 SDK, GTK 3, WebKitGTK 4.1, libnotify4, Python 3, Xvfb, xauth, openbox, x11-utils and xdotool. For tray actions install python-xlib 0.33. Run as a normal user. The XEmbed test owns the tray selection so never point it at your desktop.

```sh
dotnet publish samples/Background -c Release -r linux-x64 --self-contained false -o artifacts/runtime
xvfb-run -a python3 benchmarks/runtime.py artifacts/runtime/Background > runtime.ndjson
```

The first launch uses a fresh home and measures the UI loop at startup, then deliberately holds it idle for the no-window sample. Use open_ms for that first window. Only launches 1 and 2 start a window immediately and give a warm process-to-interaction time. A fresh profile does not flush the OS page cache. The first ping from the loaded local asset marks interaction. Interop times are 100 intervals between consecutive native handlers in a chain of 101 sequential ping/reply calls, including JS promise scheduling. A close is measured through the native Closed callback. Settled samples follow a one-second grace period and an idle interval. Look at trends over additional cycles before treating growth as a leak.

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
