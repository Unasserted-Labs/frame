"""Opt-in real-time retention trials. Each observation starts a fresh Compact process."""
import argparse
import itertools
import json
import math
from pathlib import Path
import random
from statistics import median
import subprocess

parser = argparse.ArgumentParser()
parser.add_argument('binary', type=Path, help='Release Compact apphost executable')
parser.add_argument('--retentions', type=int, nargs='+', default=[0, 5, 30])
parser.add_argument('--delays', type=int, nargs='+', default=[1, 5, 15, 60])
parser.add_argument('-n', type=int, default=3, help='repeats per combination')
args = parser.parse_args()
if args.n < 1 or not all(0 <= x <= 86400 for x in args.retentions) or not all(1 <= x <= 86400 for x in args.delays):
    parser.error('use positive repeats, retention 0..86400 and delay 1..86400 in seconds')

exe = args.binary.resolve(strict=True)
groups = {key: [] for key in itertools.product(args.retentions, args.delays)}
rng = random.Random(0)
for trial in range(1, args.n + 1):
    order = list(groups)
    rng.shuffle(order)
    for keep, delay in order:
        output = subprocess.check_output([exe, '--benchmark', str(keep), str(delay)],
                                         text=True, timeout=delay + 90)
        row = json.loads(output)
        if row['reused'] != (delay < keep):
            raise RuntimeError(f'Unexpected result: {row}')
        groups[keep, delay].append(row)
        print(json.dumps(dict(phase='trial', trial=trial, **row)), flush=True)

for (keep, delay), rows in groups.items():
    summary = dict(phase='summary', retention_s=keep, delay_s=delay, reused=delay < keep, n=len(rows))
    for metric in ('first_ms', 'reopen_ms'):
        values = sorted(r[metric] for r in rows)
        summary[metric] = dict(p50=median(values), p95=values[math.ceil(.95 * len(values)) - 1])
    print(json.dumps(summary))
