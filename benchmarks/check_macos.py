"""Check candidate startup trace coverage in a macOS compare.py run."""
import argparse
import json
import math
from collections import defaultdict
from pathlib import Path

from compare import TRACE_STAGES


def check(rows):
    rows = iter(rows)
    env = next(rows, {})
    if env.get('phase') != 'environment' or not env.get('trace') or min(env['pairs'], env['cycles']) < 1:
        raise ValueError('Expected a comparison with tracing enabled')

    # The pinned control can predate these markers. WebKit policy callbacks
    # may interleave with the synchronous load request and window activation.
    seen = defaultdict(set)
    for row in rows:
        if row['phase'] != 'native' or row['build'] != 'candidate':
            continue
        window = row['window']
        engine = 'WKWebView' if window else 'AppKit'
        if row['engine'] != engine or row['cycle'] != (window - 1 if window else None):
            raise ValueError('Unexpected macOS engine or cycle for window ' + str(window))
        if not math.isfinite(row['elapsed_ms']) or row['elapsed_ms'] < 0:
            raise ValueError('Invalid elapsed time for ' + engine)
        seen[row['pair'], row['profile'], window].add(row['stage'])

    for pair in range(env['pairs']):
        for profile in ('fresh', 'reused'):
            for window in range(env['cycles'] + 1):
                engine = 'WKWebView' if window else 'AppKit'
                missing = TRACE_STAGES[engine] - seen[pair, profile, window]
                if missing:
                    raise ValueError(f"Missing {engine} {', '.join(sorted(missing))} "
                                     f"for candidate pair {pair}, {profile}, window {window}")


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('results', type=Path)
    args = parser.parse_args()
    with args.results.open(encoding='utf-8') as stream:
        try:
            check(map(json.loads, stream))
        except ValueError as error:
            parser.error(str(error))
