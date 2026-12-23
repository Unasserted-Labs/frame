#!/usr/bin/env python3
"""Linux X11 packaged app benchmark. Use one isolated 1600x1100 Xvfb display.

Start openbox, then run python3 bench_apps.py atlas ./AtlasDesktop electron.
For dispatch also install python-xlib and place tray_driver.py alongside.
Each invocation uses a fresh profile. Subsequent launches reuse that profile.
The visible-window probe measures mapping, not completion of React rendering.
"""
import argparse
import contextlib
import http.client
import json
import os
from pathlib import Path
import platform
import re
import signal
import socket
import subprocess
import tempfile
from time import monotonic, sleep

TICKS = os.sysconf("SC_CLK_TCK")


def milliseconds(start):
    return round((monotonic() - start) * 1000, 1)


def health(port):
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=0.2)
    try:
        conn.request("GET", "/health")
        return conn.getresponse().status == 200
    except (OSError, http.client.HTTPException):
        return False
    finally:
        conn.close()


def released(port):
    with socket.socket() as sock:
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        try:
            sock.bind(("127.0.0.1", port))
            sock.listen(1)
            return True
        except OSError:
            return False


def tree(root):
    """Track descendants, including worker grandchildren with their own process groups."""
    rows = {}
    for path in Path("/proc").glob("[0-9]*/stat"):
        try:
            fields = path.read_text().rsplit(")", 1)[1].split()
            if fields[0] != "Z":
                # pid, parent, group, own + reaped children CPU ticks, start tick
                rows[int(path.parent.name)] = (int(fields[1]), int(fields[2]),
                                               sum(map(int, fields[11:15])), int(fields[19]))
        except (OSError, ValueError, IndexError):
            continue
    pids = {pid for pid, (_, group, _, _) in rows.items() if pid == root or group == root}
    while True:
        found = {pid for pid, (parent, *_) in rows.items() if parent in pids}
        if found <= pids:
            break
        pids |= found
    return {(pid, rows[pid][3]): rows[pid][2] for pid in pids}


def sample(pid, seconds):
    """Sum proportional set size once at the end. Report unavailable PSS, never impute it."""
    before = tree(pid)
    start = monotonic()
    sleep(seconds)
    after = tree(pid)
    elapsed = monotonic() - start
    ticks = sum(after.values()) - sum(before.values())
    pss, rss, unreadable = 0, 0, 0
    has_rss = True
    for child, _ in after:
        try:
            values = Path(f"/proc/{child}/smaps_rollup").read_text()
            pss += int(re.search(r"^Pss:\s+(\d+)", values, re.M)[1])
            rss += int(re.search(r"^Rss:\s+(\d+)", values, re.M)[1])
        except (OSError, TypeError):
            # Chromium may protect smaps on sandboxed processes. Keep RSS
            # separate from PSS, since shared pages can appear in several RSSs.
            unreadable += 1
            try:
                values = Path(f"/proc/{child}/status").read_text()
                rss += int(re.search(r"^VmRSS:\s+(\d+)", values, re.M)[1])
            except (OSError, TypeError):
                has_rss = False
    stable = before.keys() == after.keys()
    return dict(processes=len(after), unreadable=unreadable, tree_stable=stable,
                pss_kib=None if unreadable else pss, rss_kib=rss if has_rss else None,
                sampled_seconds=round(elapsed, 3), cpu_ticks=ticks,
                cpu_one_core_pct=round(ticks * 100 / TICKS / elapsed, 3) if stable and ticks >= 0 else None)


def x11(*args):
    return subprocess.check_output(args, text=True, stderr=subprocess.DEVNULL, timeout=6)


def window(kind, review=False):
    # Ignore splash/tray/helper windows. Match the X11 client, not its WM decorations.
    # A client can disappear while xwininfo is walking the tree (BadWindow).
    # Retry the whole snapshot, never interpret a failed listing as a close.
    for attempt in range(4):
        try:
            listing = x11("xwininfo", "-root", "-tree")
            break
        except subprocess.CalledProcessError:
            if attempt == 3:
                raise
            sleep(.04)
    for line in listing.splitlines():
        match = re.match(r'^\s*(0x[0-9a-fA-F]+)\s+"([^"]+)"[^\n]*?\s(\d+)x(\d+)[+-]', line)
        if not match or not match[2].lower().startswith(kind):
            continue
        width, height = map(int, match.groups()[2:])
        if height < 450 or width < 400 or (width < 800) != review:
            continue
        try:
            if "IsViewable" in x11("xwininfo", "-id", match[1]):
                return match[1], width, height
        except subprocess.CalledProcessError:
            pass
    return None


def close_window(identifier):
    x11("xdotool", "windowactivate", "--sync", identifier, "key", "--clearmodifiers", "alt+F4")


def wait_for(check, timeout, description, proc=None):
    end = monotonic() + timeout
    while monotonic() < end:
        if proc and proc.poll() is not None:
            raise RuntimeError(f"App exited during {description}")
        result = check()
        if result:
            return result
        sleep(.04)
    raise TimeoutError(description)


def benchmark(args, profile, port, run, emit):
    env = {key: val for key, val in os.environ.items() if not key.lower().startswith(
        ("dispatch__", "database__", "server__", "atlas__", "atlas_", "integrations__", "git_"))}
    env.update(HOME=str(profile), XDG_CONFIG_HOME=str(profile / "config"),
               XDG_CACHE_HOME=str(profile / "cache"), XDG_DATA_HOME=str(profile / "share"),
               DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(profile / "bundles"), Integrations__AgentPort="0",
               Dispatch__Port=str(port), Dispatch__DataDirectory=str(profile / "data"))
    desktop = args.kind == "dispatch"
    if desktop:
        from tray_driver import TrayDriver
        tray = TrayDriver()
    options = ["--desktop"] if desktop else ["--port", str(port), "--data-dir", str(profile / "data")]
    start = monotonic()
    proc = subprocess.Popen([args.executable, *options], env=env, cwd=profile, start_new_session=True,
                            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        timings = {}

        def ready():
            if "health_ms" not in timings and health(port):
                timings["health_ms"] = milliseconds(start)
            visible = window(args.kind)
            if visible:
                timings.setdefault("mapped_ms", milliseconds(start))
            return visible if "health_ms" in timings else None

        native = wait_for(ready, 60, "first window and HTTP health", proc)
        emit("start", profile="fresh" if run == 1 else "reused", **timings)
        if desktop:
            tray.wait_for_icon()
        for cycle in range(args.cycles if desktop else 1):
            review = cycle % 2 == 1
            if cycle:
                start = monotonic()
                (tray.review if review else tray.workspace)()
                native = wait_for(lambda: window(args.kind, review), 20, "reopen", proc)
                emit("reopen", cycle=cycle, review=review, mapped_ms=milliseconds(start))
            sleep(args.settle)
            if review:
                # The first header button expands the 550 px empty review window.
                x11("xdotool", "windowactivate", "--sync", native[0], "mousemove",
                    "--window", native[0], str(native[1] - 81), "28", "click", "1")
                native = wait_for(lambda: window(args.kind), 10, "review expansion", proc)
                emit("expanded", cycle=cycle, width=native[1])
                sleep(args.settle)
            emit("active", cycle=cycle, **sample(proc.pid, args.idle))
            start = monotonic()
            close_window(native[0])
            wait_for(lambda: not window(args.kind), 15, "window close")
            emit("closed", cycle=cycle, close_ms=milliseconds(start))
            if desktop:
                sleep(args.settle)
                if proc.poll() is not None or not health(port):
                    raise RuntimeError("Host stopped after window close")
                emit("background", cycle=cycle, **sample(proc.pid, args.idle))
        if desktop:
            start = monotonic()
            tray.quit()
        code = proc.wait(timeout=25)
        wait_for(lambda: released(port), 10, "HTTP port release")
        emit("exit", exit_code=code, port_released=True, shutdown_ms=milliseconds(start))
        if code:
            raise RuntimeError(f"Unexpected application exit code {code}")
    finally:
        with contextlib.suppress(ProcessLookupError):
            os.killpg(proc.pid, signal.SIGKILL)
        proc.wait()
        if desktop:
            tray.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kind", choices=["atlas", "dispatch"])
    parser.add_argument("executable", type=Path)
    parser.add_argument("label")
    parser.add_argument("--runs", type=int, default=2)
    parser.add_argument("--cycles", type=int, default=3)
    parser.add_argument("--settle", type=float, default=3)
    parser.add_argument("--idle", type=float, default=5)
    args = parser.parse_args()
    if min(args.runs, args.cycles, args.idle) <= 0 or args.settle < 0:
        parser.error("Expected positive counts and sampling intervals")
    args.executable = args.executable.resolve(strict=True)
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]

    def emit(phase, **data):
        print(json.dumps(dict(app=args.kind, label=args.label, run=run, phase=phase, **data)), flush=True)

    run = 0
    cpu = re.search(r"^model name\s*:\s*(.*)", Path("/proc/cpuinfo").read_text(), re.M)
    emit("environment", cpu=cpu[1] if cpu else "unknown", cores=os.cpu_count(), kernel=platform.release(),
         os=platform.freedesktop_os_release()["PRETTY_NAME"], machine=platform.machine(),
         ticks_per_second=TICKS, settle_seconds=args.settle, idle_seconds=args.idle)
    with tempfile.TemporaryDirectory() as profile:
        for run in range(1, args.runs + 1):
            benchmark(args, Path(profile), port, run, emit)


if __name__ == "__main__":
    main()
