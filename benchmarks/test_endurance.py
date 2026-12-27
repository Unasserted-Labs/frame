"""Protocol, failure handling and budget tests without launching a desktop."""
from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
import json
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

import endurance as suite


class EnduranceTests(unittest.TestCase):
    def setUp(self):
        self.args = suite.parse([sys.executable])
        self.trial = suite.Trial('active', self.args, StringIO())
        self.trial.tree = Mock()
        self.trial.tree.sample.return_value = dict(memory_kind='pss', memory_mib=200, processes=2,
                                                   handles=40, threads=10, cpu_percent=None)

    def event(self, phase, **fields):
        self.trial.events.put(json.dumps(dict(phase=phase, **fields)))

    def test_workday_is_per_scenario_and_pressure_is_separate(self):
        args = suite.parse([sys.executable, '--profile', 'shift'])
        self.assertEqual((28800, 1000, 100), (args.duration, args.cycles, args.faults))
        self.assertNotIn('pressure', suite.STANDARD)
        invalid = [['--cycles', '0'], ['--pressure-mib', '1'], ['--scenario', 'pressure'],
                   ['--scenario', 'pressure', '--pressure-mib', '1025'], ['--max-growth-mib', 'nan']]
        for options in invalid:
            with self.subTest(options), redirect_stderr(StringIO()), self.assertRaises(SystemExit):
                suite.parse([sys.executable, *options])

    def test_heartbeat_does_not_extend_deadline(self):
        self.event('sample', messages=0, dropped=0, latency_ms=[])
        self.event('ready', windows=1)
        with patch('endurance.monotonic', side_effect=[0, 0, 1, self.args.timeout + 1]):
            with self.assertRaises(TimeoutError):
                self.trial.wait('ready')

    def test_unusable_view_missing_ack_dropped_or_unexpected_exit_fails(self):
        self.event('ready', windows=0)
        with self.assertRaises(RuntimeError):
            self.trial.wait('ready')
        self.event('sample', messages=1, dropped=0, latency_ms=[])
        with self.assertRaises(ValueError):
            self.trial.wait('sample')
        self.event('done', messages=1, dropped=1, latency_ms=[1])
        with self.assertRaises(RuntimeError):
            self.trial.wait('done')
        self.event('failed', kind='RendererExited')
        with self.assertRaises(RuntimeError):
            self.trial.wait('sample')
        self.trial.proc = Mock()
        self.trial.events.put(None)
        with self.assertRaisesRegex(RuntimeError, 'EOF'):
            self.trial.wait('done')

    def test_counts_tail_latency_and_checks_monotonicity(self):
        self.event('sample', messages=2, dropped=0, latency_ms=[1, 3.21])
        self.event('done', messages=3, dropped=0, latency_ms=[2])
        self.trial.wait('done')
        report = self.trial.report()
        self.assertEqual((3, 2, 3.3), (report['latency_samples'], report['p50_ms'], report['p95_ms']))
        with self.assertRaises(ValueError):
            self.trial.counters(dict(messages=2, dropped=0, latency_ms=[]))

    def test_each_interruption_requires_correct_failure_and_new_ready(self):
        self.trial.scenario = 'renderer'
        self.trial.tree.kill_renderer.return_value = 123
        self.event('failed', kind='RendererExited')
        self.event('ready', windows=1)
        self.event('failed', kind='WebView')
        with self.assertRaisesRegex(RuntimeError, 'renderer failure'):
            self.trial.renderer()
        self.assertEqual(1, self.trial.recovered)

    def test_pressure_guard_and_release(self):
        pressure = suite.Pressure()
        with self.assertRaises(RuntimeError):
            pressure.adjust(4, 1026)
        pressure.adjust(1, 2048)
        block = pressure.blocks[0]
        self.assertEqual(1, block[0])
        pressure.adjust(0, None)
        self.assertTrue(block.closed)

    def test_trend_excludes_missing_metrics_and_keeps_disjoint_endpoints(self):
        metric = suite.Trend()
        for value in [None, 3, 20, 7]:
            metric.add(value)
        self.assertEqual(metric.report(), dict(samples=3, window=1, first=3, last=7, delta=4, peak=20))
        for i in range(1000):
            metric.add(i)
        self.assertEqual(metric.report()['window'], 20)
        self.assertEqual(metric.report()['last'], 989.5)

    def test_failure_keeps_partial_results_and_returns_nonzero(self):
        self.args.scenario = 'active'
        with TemporaryDirectory() as root, patch.object(suite.Trial, 'run', side_effect=TimeoutError('stalled')):
            self.args.output = suite.Path(root) / 'test'
            with redirect_stdout(StringIO()):
                self.assertEqual(suite.run(self.args), 1)
            result = json.loads((self.args.output / 'summary.json').read_text())['results'][0]
            self.assertEqual(result['status'], 'failed')
            self.assertIn('stalled', (self.args.output / 'active.ndjson').read_text())


if __name__ == '__main__':
    unittest.main()
