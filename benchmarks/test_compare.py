"""Run with python benchmarks/test_compare.py on any benchmark host."""
from io import BytesIO
import unittest

from check_macos import check
from compare import TRACE_STAGES, read_trace


class TraceTests(unittest.TestCase):
    def test_only_known_numeric_markers_reach_results(self):
        stream = BytesIO(
            b'FRAME AppKit 0 started 3.149 ms\n'
            b'FRAME WKWebView 2 first-message 42,500 ms\r\n'
            b'FRAME GTK 1 webkit-ready 12.30 ms\n'
            b'FRAME WebView2 1 controller-ready 2.00 ms\n'
            b'\xff private log\n'
            b'FRAME AppKit 1 application 2.00 ms\n'
            b'FRAME WKWebView 0 created 2.00 ms\n'
            b'FRAME WKWebView 1 controller-ready 2.00 ms\n'
            b'FRAME AppKit 0 secret 2.00 ms\n'
            b'FRAME AppKit 0 menu -1.00 ms\n'
            b'FRAME WKWebView 1 finished NaN ms\n'
            b'FRAME WKWebView 1 navigation 1.00 ms https://example.org/private\n'
            b'token FRAME AppKit 0 started 3.149 ms\n')
        markers = []
        read_trace(stream, markers)
        self.assertEqual(markers, [
            dict(engine='AppKit', window=0, cycle=None, stage='started', elapsed_ms=3.149),
            dict(engine='WKWebView', window=2, cycle=1, stage='first-message', elapsed_ms=42.5),
            dict(engine='GTK', window=1, cycle=0, stage='webkit-ready', elapsed_ms=12.3),
            dict(engine='WebView2', window=1, cycle=0, stage='controller-ready', elapsed_ms=2.0),
        ])

    def test_requires_each_candidate_launch_and_reopen(self):
        rows = [dict(phase='environment', trace=True, pairs=1, cycles=2)]
        for profile in ('fresh', 'reused'):
            for window, engine in enumerate(('AppKit', 'WKWebView', 'WKWebView')):
                for stage in sorted(TRACE_STAGES[engine]):
                    rows.append(dict(phase='native', pair=0, build='candidate', profile=profile,
                                     window=window, engine=engine, cycle=window - 1 if window else None,
                                     stage=stage, elapsed_ms=1.0))
        check(rows)
        for stage, window in [('started', 0), ('first-message', 2)]:
            with self.subTest(stage=stage):
                marker = next(r for r in rows if r.get('stage') == stage and r['window'] == window)
                marker['build'] = 'baseline'
                with self.assertRaisesRegex(ValueError, stage):
                    check(rows)
                marker['build'] = 'candidate'


if __name__ == '__main__':
    unittest.main()
