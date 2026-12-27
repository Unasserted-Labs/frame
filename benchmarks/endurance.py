"""Drive the FRAME endurance host. Run each scenario in a fresh process and profile."""
import argparse
import json
import math
import mmap
import platform
import subprocess
import sys
import threading
from collections import Counter, deque
from datetime import datetime, timezone
from pathlib import Path
from queue import Empty, Queue
from statistics import median
from tempfile import TemporaryDirectory
from time import monotonic, sleep

from compare import environment, stop
from endurance_metrics import ProcessTree, renderer_supported

STANDARD = ('idle', 'active', 'dashboard', 'multi', 'lifecycle', 'renderer')
MIB = 1024 * 1024


def system_oom_kills():
    # Linux reports host-wide kills. This is correlation data, never a cause of exit.
    if sys.platform == 'linux':
        try:
            for line in Path('/proc/vmstat').read_text().splitlines():
                if line.startswith('oom_kill '):
                    return int(line.split()[1])
        except (OSError, ValueError):
            pass
    return None


class Trend:
    """Keep at most two disjoint windows of observations and a peak."""
    def __init__(self):
        self.first = []
        self.last = deque(maxlen=20)
        self.peak = None
        self.count = 0

    def add(self, value):
        if value is not None:
            self.count += 1
            self.peak = value if self.peak is None else max(self.peak, value)
            if len(self.first) < self.last.maxlen:
                self.first.append(value)
            self.last.append(value)

    def report(self):
        n = min(len(self.first), self.count // 2)
        start = median(self.first[:n]) if n else None
        end = median(list(self.last)[-n:]) if n else None
        return dict(samples=self.count, peak=self.peak, window=n, first=start, last=end,
                    delta=round(end - start, 3) if n else None)


class Pressure:
    """Apply external, explicitly bounded pressure and release it before the final quarter."""
    def __init__(self):
        self.blocks = []
        self.size = 0

    def adjust(self, target, available):
        if not target:
            for block in self.blocks:
                block.close()
            self.blocks.clear()
            self.size = 0
            return
        extra = target - self.size
        if available is None or available - extra < 1024 or target > (available + self.size) / 4:
            raise RuntimeError('Insufficient free memory for the requested pressure budget')
        if extra > 0:
            block = mmap.mmap(-1, extra * MIB)
            self.blocks.append(block)
            for offset in range(0, len(block), mmap.PAGESIZE):
                block[offset] = 1
            self.size = target


class Trial:
    def __init__(self, scenario, args, log):
        self.scenario, self.args, self.log = scenario, args, log
        self.start = monotonic()
        self.events = Queue(maxsize=64)
        self.metrics = {key: Trend() for key in ('memory_mib', 'processes', 'threads', 'handles', 'cpu_percent')}
        self.latency = Counter()
        self.recovery = Trend()
        self.pressure = Pressure()
        self.messages = self.dropped = self.cycles = self.recovered = 0
        self.kind = None
        self.oom_start = system_oom_kills()

    def record(self, phase, **fields):
        row = dict(elapsed_s=round(monotonic() - self.start, 4), phase=phase, **fields)
        print(json.dumps(row, allow_nan=False), file=self.log, flush=True)

    def sample(self, row, include=True):
        snapshot = self.tree.sample()
        self.kind = snapshot['memory_kind']
        if include:
            for name, metric in self.metrics.items():
                metric.add(snapshot[name])
        self.record(**row, **snapshot, pressure_mib=self.pressure.size, system_oom_kills=system_oom_kills())
        return snapshot

    def counters(self, row):
        messages, dropped = row['messages'], row['dropped']
        if type(messages) is not int or type(dropped) is not int or messages < self.messages or dropped < 0:
            raise ValueError('Invalid or decreasing counters')
        self.messages, previous = messages, self.messages
        self.dropped = dropped
        if row['phase'] == 'error':
            raise RuntimeError(row['message'])
        if dropped:
            raise RuntimeError(f'{dropped} lost messages')
        values = row['latency_ms']
        if not isinstance(values, list) or len(values) != messages - previous:
            raise ValueError('Incomplete latency accounting')
        for ms in values:
            if not math.isfinite(ms) or ms < 0 or ms > self.args.timeout * 1000:
                raise ValueError('Invalid or timed-out bridge latency')
            self.latency[math.ceil(ms * 10)] += 1

    def read(self):
        with self.proc.stdout as stream:
            for line in stream:
                self.events.put(line)
        self.events.put(None)

    def command(self, name):
        self.proc.stdin.write((name + '\n').encode('ascii'))
        self.proc.stdin.flush()

    def wait(self, phase):
        # Intermediate heartbeats must never prolong a missing close, recovery or shutdown.
        deadline = monotonic() + self.args.timeout
        while True:
            remaining = deadline - monotonic()
            try:
                if remaining <= 0:
                    raise Empty
                line = self.events.get(timeout=remaining)
            except Empty:
                raise TimeoutError('Timed out waiting for ' + phase) from None
            if line is None:
                raise RuntimeError(f'Unexpected EOF waiting for {phase}, exit {self.proc.poll()}')
            row = json.loads(line)
            event = row['phase']
            if event == 'sample':
                # Trend windows compare the same point in each cycle or recovery.
                snapshot = self.sample(row, include=phase == 'sample' and self.scenario != 'renderer')
                self.counters(row)
                if phase == 'sample':
                    return row | snapshot
                continue
            self.record(**row)
            if event == 'error':
                self.counters(row)
            if event != phase:
                detail = f" ({row['kind']}, {row.get('reason')})" if event == 'failed' else ''
                raise RuntimeError(f'Expected {phase}, received {event}{detail}')
            if phase == 'ready':
                expected = {'idle': 0, 'multi': 4}.get(self.scenario, 1)
                if row['windows'] != expected:
                    raise RuntimeError('Incorrect number of usable windows')
            if phase == 'done':
                self.counters(row)
            return row

    def timed(self, ready):
        started = progress = monotonic()
        baseline = ready['sequences']
        if len(baseline) != ready['windows']:
            raise RuntimeError('Missing starting sequences')
        reached = advanced = False
        released_at = None
        while True:
            sample = self.wait('sample')
            now = monotonic()
            fraction = (now - started) / self.args.duration
            current = sample['sequences']
            if len(current) != len(baseline) or any(a < b for a, b in zip(current, baseline)):
                raise RuntimeError('Invalid view progress')
            if all(a > b for a, b in zip(current, baseline)):
                baseline = current
                progress = now
                advanced = True
            if now - progress >= self.args.timeout:
                raise TimeoutError('A view stopped making progress')
            if fraction >= 1:
                if not advanced:
                    raise RuntimeError('Not every view advanced after startup')
                if self.scenario == 'pressure' and (released_at is None or self.messages <= released_at):
                    raise RuntimeError('Missing pressure plateau or post-release activity')
                break
            if self.scenario == 'pressure':
                budget = self.args.pressure_mib
                target = min(budget, math.ceil(2 * fraction * budget)) if fraction < .75 else 0
                self.pressure.adjust(target, sample['available_mib'])
                reached |= target == budget
                if reached and not target and released_at is None:
                    released_at = self.messages

    def lifecycle(self):
        for i in range(self.args.cycles):
            if i:
                self.command('open')
                self.wait('ready')
            self.command('close')
            self.wait('closed')
            self.cycles += 1
            sleep(.2)  # allow asynchronous renderer teardown before measuring the closed state
            self.sample(dict(phase='after_close', cycle=self.cycles))

    def renderer(self):
        for _ in range(self.args.faults):
            deadline = monotonic() + self.args.timeout
            while (pid := self.tree.kill_renderer()) is None:
                if monotonic() > deadline:
                    raise TimeoutError('No verified child renderer')
                self.wait('sample')
            start = monotonic()
            self.record('injected', pid=pid)
            if self.wait('failed')['kind'] != 'RendererExited':
                raise RuntimeError('Expected a renderer failure')
            self.wait('ready')
            elapsed = round(1000 * (monotonic() - start), 3)
            self.recovery.add(elapsed)
            self.recovered += 1
            self.sample(dict(phase='recovered', attempt=self.recovered, recovery_ms=elapsed))

    def run(self, home):
        self.proc = subprocess.Popen([self.args.binary, self.scenario], env=environment(home),
                                     stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        try:
            self.tree = ProcessTree(self.proc.pid)
            threading.Thread(target=self.read, daemon=True).start()
            ready = self.wait('ready')
            if self.scenario == 'lifecycle':
                self.lifecycle()
            elif self.scenario == 'renderer':
                self.renderer()
            else:
                self.timed(ready)
            self.command('quit')
            self.wait('done')
            code = self.proc.wait(timeout=self.args.timeout)
            if code:
                raise RuntimeError(f'Host exited with code {code}')
            minimum = {'idle': 0, 'lifecycle': self.cycles, 'renderer': self.recovered + 1, 'multi': 4}
            if self.messages < minimum.get(self.scenario, 1):
                raise RuntimeError('Missing completed bridge round trips')
        finally:
            self.pressure.adjust(0, None)
            stop(self.proc)

    def report(self):
        total = sum(self.latency.values())

        def percentile(p):
            n = math.ceil(total * p)
            for bucket, count in sorted(self.latency.items()):
                n -= count
                if n <= 0:
                    return bucket / 10
            return None

        end = system_oom_kills()
        kills = end - self.oom_start if end is not None and self.oom_start is not None else None
        return dict(scenario=self.scenario, system_oom_kills_delta=kills, seconds=round(monotonic() - self.start, 3),
                    cycles=self.cycles, recoveries=self.recovered, recovery_ms=self.recovery.report(),
                    messages=self.messages, dropped=self.dropped, latency_samples=total,
                    p50_ms=percentile(.5), p95_ms=percentile(.95), p99_ms=percentile(.99),
                    memory_kind=self.kind, **{k: v.report() for k, v in self.metrics.items()})


def parse(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('binary', type=Path)
    parser.add_argument('--profile', choices=('smoke', 'shift'), default='smoke')
    parser.add_argument('--scenario', choices=(*STANDARD, 'pressure', 'all'), default='all')
    parser.add_argument('--duration', type=int, help='Seconds per continuous workload')
    parser.add_argument('--cycles', type=int)
    parser.add_argument('--faults', type=int)
    parser.add_argument('--timeout', type=int, default=30, help='Seconds per expected response')
    parser.add_argument('--pressure-mib', type=int, help='Required for pressure only, 1–1024 MiB')
    parser.add_argument('--max-growth-mib', type=float, help='Optional limit on median memory growth')
    parser.add_argument('--output', type=Path, help='New directory for raw samples and summary.json')
    args = parser.parse_args(argv)
    shift = args.profile == 'shift'
    duration = 28800 if shift else (12 if args.scenario == 'pressure' else 5)
    for name, default in [('duration', duration), ('cycles', 1000 if shift else 3),
                          ('faults', 100 if shift else 2), ('timeout', 30)]:
        if getattr(args, name) is None:
            setattr(args, name, default)
        if getattr(args, name) < 1:
            parser.error(f'{name} must be positive')
    if args.scenario == 'pressure':
        if not args.pressure_mib or not 1 <= args.pressure_mib <= 1024:
            parser.error('Set --pressure-mib between 1 and 1024 for the pressure scenario')
        if args.duration < 8:
            parser.error('Use at least 8 seconds for pressure')
    elif args.pressure_mib is not None:
        parser.error('Pressure requires --scenario pressure')
    if args.max_growth_mib is not None and not 0 <= args.max_growth_mib < math.inf:
        parser.error('Growth limit must be finite and nonnegative')
    if args.scenario == 'renderer' and not renderer_supported():
        parser.error('Renderer injection requires Windows or Linux')
    args.binary = args.binary.resolve(strict=True)
    args.output = args.output or Path('artifacts') / datetime.now(timezone.utc).strftime('endurance-%Y%m%dT%H%M%SZ')
    return args


def run(args):
    args.output.mkdir(parents=True, exist_ok=False)
    results = []
    report = dict(started=datetime.now(timezone.utc).isoformat(), platform=platform.platform(),
                  settings=vars(args), results=results)
    for scenario in STANDARD if args.scenario == 'all' else [args.scenario]:
        print(f'Running {scenario} in {args.output}', flush=True)
        if scenario == 'renderer' and not renderer_supported():
            result = dict(scenario=scenario, status='skipped', reason='No safe renderer ancestry on this platform')
        else:
            with (args.output / f'{scenario}.ndjson').open('x', encoding='utf-8') as log:
                trial = Trial(scenario, args, log)
                try:
                    with TemporaryDirectory(ignore_cleanup_errors=True) as home:
                        trial.run(Path(home))
                    delta = trial.metrics['memory_mib'].report()['delta']
                    if args.max_growth_mib is not None and (delta is None or delta > args.max_growth_mib):
                        raise RuntimeError(f'Memory growth limit failed, measured {delta} MiB')
                    result = dict(status='passed', **trial.report())
                except Exception as error:
                    message = f'{type(error).__name__}: {error}'
                    trial.record('error', message=message)
                    result = dict(status='failed', error=message, **trial.report())
        results.append(result)
        path = args.output / 'summary.json'
        temp = path.with_suffix('.tmp')
        temp.write_text(json.dumps(report, indent=2, default=str, allow_nan=False), encoding='utf-8')
        temp.replace(path)
        print(json.dumps(result), flush=True)
    return int(any(r['status'] == 'failed' for r in results))


if __name__ == '__main__':
    sys.exit(run(parse()))
