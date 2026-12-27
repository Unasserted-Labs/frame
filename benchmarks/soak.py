"""Repeatedly dispose and recreate the real view in one background host."""
import argparse
from pathlib import Path
from statistics import median
from tempfile import TemporaryDirectory

from compare import MEMORY, emit, run


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('binary', type=Path)
    parser.add_argument('--cycles', type=int, default=30)
    parser.add_argument('--idle', type=float, default=0.05)
    parser.add_argument('--timeout', type=float, default=45)
    parser.set_defaults(trace=False, soak=True)
    args = parser.parse_args()
    if args.cycles < 10 or args.idle <= 0 or args.timeout <= 0:
        parser.error('Use at least ten cycles and positive timeouts.')
    with TemporaryDirectory(ignore_cleanup_errors=True) as profile:
        rows = run(args.binary.resolve(strict=True), Path(profile), args, {'build': 'candidate'})
    snapshots = [r for phase, r in rows if phase == 'settled']
    if len(snapshots) != args.cycles:
        raise RuntimeError('Missing close acknowledgement')
    def measured(group):
        values = [r[MEMORY + '_bytes'] for r in group if r['tree_stable'] and r[MEMORY + '_bytes'] is not None]
        return median(values) if values else None
    emit('complete', cycles=args.cycles, memory=MEMORY,
         first_five_settled_bytes=measured(snapshots[:5]), last_five_settled_bytes=measured(snapshots[-5:]))


if __name__ == '__main__':
    main()
