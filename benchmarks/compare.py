"""Paired Background executable benchmark. Requires Python 3.10+ and psutil.

Use matching Release builds on one desktop. Each pair receives two new
directories. Each build launches twice in its own directory. "Reused" refers
to that directory, not a promise that WKWebView persists a browser cache.
System daemons and reparented helpers outside the process tree are excluded.
"""
import argparse
import json
import math
import os
import platform
import random
import re
import subprocess
import sys
import tempfile
import threading
from collections import defaultdict
from pathlib import Path
from queue import Empty, Queue
from statistics import median
from time import monotonic, sleep

import psutil


# macOS hosted runners can read resident memory but reject psutil's privileged
# full-info query. Keep the native counter name and scope in every result.
MEMORY = {'win32': 'private', 'darwin': 'rss', 'linux': 'pss'}[sys.platform]
# Only copy known numeric host markers into the results. Stderr can contain
# unrelated application messages, URLs or credentials.
TRACE_STAGES = {
    'AppKit': {'application', 'menu', 'started'},
    'WKWebView': {'created', 'webkit-ready', 'navigate', 'requested', 'mapped', 'document-check',
                  'document-checked', 'navigation', 'commit', 'finished', 'first-message'},
    'GTK': {'webkit-ready', 'created', 'mapped', 'navigation', 'commit', 'finished', 'first-message'},
    'WebView2': {'created', 'mapped', 'environment-start', 'environment-ready', 'controller-ready',
                 'navigate', 'navigation', 'document-check', 'document-checked', 'commit', 'finished',
                 'first-message'},
}
TRACE = re.compile(
    rb'FRAME (GTK|WebView2|AppKit|WKWebView) (0|[1-9][0-9]{0,19}) '
    rb'([a-z-]{1,32}) ([0-9]{1,15}[.,][0-9]{1,9}) ms')


def read_trace(stream, markers):
    with stream:
        for line in stream:
            match = TRACE.fullmatch(line.strip())
            if not match:
                continue
            engine, window, stage, elapsed = match.groups()
            engine, window, stage = engine.decode(), int(window), stage.decode()
            if stage not in TRACE_STAGES[engine] or (window == 0) != (engine == 'AppKit'):
                continue
            # AppKit startup happens once per process, before any open cycle.
            # Background creates one WebView per cycle, numbered from one.
            markers.append(dict(engine=engine, window=window, cycle=window - 1 if window else None,
                                stage=stage, elapsed_ms=float(elapsed.replace(b',', b'.'))))


def launch_orders(pairs, seed, first):
    rng = random.Random(seed)
    orderings = [('baseline', 'candidate'), ('candidate', 'baseline')]
    orders = orderings * (pairs // 2)
    if pairs % 2:
        orders.append(rng.choice(orderings))
    rng.shuffle(orders)
    # Flip the entire schedule so a different fresh machine can run the
    # opposite build first without skewing the balance within either job.
    if first and orders[0][0] != first:
        orders = [order[::-1] for order in orders]
    return orders


def emit(phase, **fields):
    print(json.dumps(dict(phase=phase, **fields), allow_nan=False), flush=True)


def stats(values):
    values = sorted(values)
    return dict(n=len(values), median=median(values), p95=values[math.ceil(.95 * len(values)) - 1])


def snapshot(root, memory=False):
    ticks, sizes = {}, []
    unreadable = 0
    for proc in [root, *root.children(recursive=True)]:
        try:
            cpu = proc.cpu_times()
            ticks[(proc.pid, proc.create_time())] = cpu.user + cpu.system
            if memory:
                info = proc.memory_full_info() if MEMORY == 'pss' else proc.memory_info()
                sizes.append(getattr(info, MEMORY))
        except (psutil.Error, OSError, AttributeError, NotImplementedError):
            unreadable += 1
    return ticks, unreadable, sum(sizes) if not unreadable and sizes else None


def sample(root, idle):
    # Give newly created or exiting helpers time to settle before sampling.
    sleep(.5)
    before, skipped, _ = snapshot(root)
    start = monotonic()
    sleep(idle)
    after, unreadable, size = snapshot(root, memory=True)
    interval = monotonic() - start
    stable = not (skipped or unreadable) and before.keys() == after.keys()
    delta = sum(after.values()) - sum(before.values())
    return dict(processes=len(after), sampled_seconds=interval, tree_stable=stable,
                unreadable=unreadable, cpu_one_core_pct=100 * delta / interval if stable and delta >= 0 else None,
                **{MEMORY + '_bytes': size})


def environment(directory):
    home = str(directory)
    env = dict(os.environ, HOME=home, XDG_DATA_HOME=home + '/data',
               XDG_CONFIG_HOME=home + '/config', XDG_CACHE_HOME=home + '/cache')
    if sys.platform == 'win32':
        env['WEBVIEW2_USER_DATA_FOLDER'] = str(directory / 'WebView2')
    elif sys.platform == 'darwin':
        env['CFFIXED_USER_HOME'] = home
    return env


def stop(proc):
    if proc.poll() is None:
        try:
            children = psutil.Process(proc.pid).children(recursive=True)
        except psutil.Error:
            children = []
        proc.kill()
        for child in reversed(children):
            try:
                child.kill()
            except psutil.Error:
                pass
        proc.wait(timeout=5)
    proc.stdin.close()


def run(exe, directory, args, tags):
    # A pipe reader works on both Win32 and POSIX without polling the GUI.
    messages = Queue()

    def reader():
        try:
            with proc.stdout:
                for line in proc.stdout:
                    messages.put((monotonic(), line))
        finally:
            messages.put((monotonic(), None))

    def receive(phase):
        try:
            stamp, line = messages.get(timeout=args.timeout)
        except Empty:
            raise TimeoutError('No ' + phase + ' event') from None
        if line is None:
            raise RuntimeError(f'EOF waiting for {phase}, exit code {proc.poll()}')
        msg = json.loads(line)
        if msg.get('phase') != phase:
            raise ValueError('Unexpected event while waiting for ' + phase)
        return stamp, msg

    def command(name):
        proc.stdin.write((name + '\n').encode('ascii'))
        proc.stdin.flush()

    def record(phase, **values):
        emit(phase, **tags, **values)
        rows.append((phase, values))

    rows = []
    env = environment(directory)
    markers = []
    trace_reader = probe = None
    if args.trace:
        env['FRAME_TRACE_STARTUP'] = '1'
    start = monotonic()
    invocation = [exe, '--soak'] if getattr(args, 'soak', False) else [exe]
    proc = subprocess.Popen(invocation, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            stderr=subprocess.PIPE if args.trace else None, env=env)
    try:
        threading.Thread(target=reader, daemon=True).start()
        if args.trace:
            trace_reader = threading.Thread(target=read_trace, args=(proc.stderr, markers), daemon=True)
            trace_reader.start()
        startup, _ = receive('background')
        root = psutil.Process(proc.pid)
        if args.trace and sys.platform == 'linux':
            # Probe both builds in the same place. Do not insert an idle sleep
            # or a process-tree walk on the launch path.
            check = monotonic()
            maps = Path(f'/proc/{proc.pid}/maps').read_bytes()
            loaded = b'/libwebkit2gtk-' in maps or b'/libjavascriptcoregtk-' in maps
            probe = dict(browser_loaded=loaded, probe_ms=1000 * (monotonic() - check))
            if loaded and tags['build'] == 'candidate':
                raise RuntimeError('Candidate mapped WebKit or JavaScriptCore before the first open')
        for cycle in range(args.cycles):
            before = monotonic()
            command('open')
            ready, result = receive('interactive')
            _, done = receive('complete')
            times = done['roundtrip_ms']
            if len(times) != 100 or any(v < 0 or not math.isfinite(v) for v in times):
                raise ValueError('Expected 100 nonnegative finite ping intervals')
            record('interactive', cycle=cycle, open_ms=result['open_ms'],
                   command_to_ready_ms=1000 * (ready - before),
                   launch_to_ready_ms=1000 * (ready - start) if cycle == 0 else None,
                   startup_ms=1000 * (startup - start) if cycle == 0 else None)
            record('interop', cycle=cycle, samples_ms=times, **stats(times))
            record('active', cycle=cycle, **sample(root, args.idle))
            before = monotonic()
            command('close')
            closed, _ = receive('closed')
            record('destroy', cycle=cycle, close_ms=1000 * (closed - before))
            record('settled', cycle=cycle, **sample(root, args.idle))
        before = monotonic()
        command('exit')
        code = proc.wait(timeout=args.timeout)
        if code:
            raise RuntimeError(f'Background exited with code {code}')
        record('shutdown', shutdown_ms=1000 * (monotonic() - before))
        return rows
    finally:
        stop(proc)
        if probe is not None:
            emit('background_probe', **tags, **probe)
        if trace_reader is not None:
            # Preserve partial traces even on a timeout. A surviving helper
            # might still hold a pipe, so never block shutdown indefinitely.
            trace_reader.join(timeout=1)
            for marker in markers:
                emit('native', **tags, **marker)


def summarize(runs):
    # Only compare completed matched launches. Keep raw partial observations
    # above to explain any failure. Use one ping median per window per pair.
    groups = defaultdict(list)
    for (pair, profile), builds in runs.items():
        if len(builds) != 2:
            continue
        for build, rows in builds.items():
            for phase, row in rows:
                for metric, value in row.items():
                    if metric == 'median' and phase == 'interop':
                        metric = 'ping_median_ms'
                    if value is None or not metric.endswith(('_ms', '_bytes', '_pct')) or isinstance(value, list):
                        continue
                    groups[(profile, phase, row.get('cycle'), metric, pair)].append((build, value))
    result = defaultdict(list)
    for (profile, phase, cycle, metric, pair), observations in groups.items():
        if len(observations) != 2:
            continue
        values = dict(observations)
        values['candidate_minus_baseline'] = values['candidate'] - values['baseline']
        for label, value in values.items():
            result[(profile, phase, cycle, metric, label)].append(value)
    for (profile, phase, cycle, metric, label), values in result.items():
        emit('summary', profile=profile, stage=phase, cycle=cycle, metric=metric, build=label, **stats(values))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('baseline', type=Path)
    parser.add_argument('candidate', type=Path)
    parser.add_argument('--pairs', type=int, default=6)
    parser.add_argument('--cycles', type=int, default=1)
    parser.add_argument('--idle', type=float, default=1.0)
    parser.add_argument('--timeout', type=float, default=30.0)
    parser.add_argument('--seed', type=int, default=42)
    parser.add_argument('--first', choices=['baseline', 'candidate'],
                        help='Choose the first build on this runner while keeping pair order balanced')
    parser.add_argument('--trace', action='store_true',
                        help='Record native startup markers and check lazy WebKit loading on Linux')
    args = parser.parse_args()
    if min(args.pairs, args.cycles) < 1 or not all(0 < x < math.inf for x in (args.idle, args.timeout)):
        parser.error('Counts, idle duration and timeout must be positive finite numbers')
    binaries = {name: getattr(args, name).resolve(strict=True) for name in ('baseline', 'candidate')}
    orders = launch_orders(args.pairs, args.seed, args.first)
    emit('environment', os=platform.platform(), machine=platform.machine(), python=platform.python_version(),
         psutil=psutil.__version__, memory=MEMORY, pairs=args.pairs, cycles=args.cycles, seed=args.seed,
         first=orders[0][0], trace=args.trace,
         idle_seconds=args.idle, timeout_seconds=args.timeout, p95_method='nearest_rank')
    runs = defaultdict(dict)
    failures = 0
    for pair, order in enumerate(orders):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            directories = {build: Path(tmp) / build for build in order}
            for path in directories.values():
                path.mkdir()
            for profile in ('fresh', 'reused'):
                for index, build in enumerate(order):
                    tags = dict(pair=pair, profile=profile, order=index, build=build)
                    if profile == 'reused' and build not in runs[(pair, 'fresh')]:
                        emit('skipped', **tags, reason='fresh launch failed')
                        continue
                    try:
                        runs[(pair, profile)][build] = run(binaries[build], directories[build], args, tags)
                    except (OSError, psutil.Error, subprocess.SubprocessError, RuntimeError,
                            KeyError, TypeError, ValueError, AttributeError) as error:
                        failures += 1
                        emit('failure', **tags, error=type(error).__name__, reason=str(error))
    summarize(runs)
    emit('complete', failures=failures, matched_launch_pairs=sum(len(row) == 2 for row in runs.values()))
    return 1 if failures else 0


if __name__ == '__main__':
    sys.exit(main())
