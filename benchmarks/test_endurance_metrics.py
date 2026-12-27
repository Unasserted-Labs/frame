"""Run with python benchmarks/test_endurance_metrics.py. No GUI or signals."""
import os
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

import psutil

import endurance_metrics as metrics


def process(pid, image='', *flags):
    proc = Mock(pid=pid)
    proc.ppid.return_value = os.getpid()
    proc.exe.return_value = image
    proc.cmdline.return_value = [image, *flags]
    proc.is_running.return_value = True
    proc.status.return_value = psutil.STATUS_RUNNING
    proc.create_time.return_value = 1
    proc.cpu_times.return_value = SimpleNamespace(user=1, system=1)
    proc.memory_full_info.return_value = SimpleNamespace(pss=metrics.MIB)
    proc.memory_info.return_value = SimpleNamespace(private=2 * metrics.MIB, rss=3 * metrics.MIB)
    proc.num_fds.return_value = 4
    proc.num_handles.return_value = 5
    proc.num_threads.return_value = 6
    return proc


class ProcessTreeTests(unittest.TestCase):
    def setUp(self):
        self.root = process(10)
        self.child = process(11, '/lib/WebKitWebProcess')
        self.root.children.return_value = [self.child]
        self.child.parents.return_value = [self.root]
        self.tree = self.new_tree()

    def new_tree(self):
        with patch.object(psutil, 'Process', return_value=self.root):
            return metrics.ProcessTree(self.root.pid)

    @patch.object(psutil, 'virtual_memory', return_value=SimpleNamespace(available=7 * metrics.MIB))
    def test_platform_counters_and_one_core_cpu(self, _):
        for platform, kind, memory, handles in [('linux', 'pss', 2, 8), ('win32', 'private', 4, 10),
                                               ('darwin', 'rss', 6, 8)]:
            with self.subTest(platform), patch.object(sys, 'platform', platform), \
                    patch.object(metrics, 'MEMORY', kind), patch.object(metrics, 'monotonic', side_effect=[0, 2]):
                tree = self.new_tree()
                self.assertEqual(tree.sample(), dict(memory_kind=kind, memory_mib=memory, processes=2,
                                                     cpu_percent=None, handles=handles, threads=12,
                                                     available_mib=7))
                self.root.cpu_times.return_value.user += 1
                self.child.cpu_times.return_value.system += 2
                self.assertEqual(tree.sample()['cpu_percent'], 150)
        self.root.children.assert_called_with(recursive=True)

    @patch.object(metrics, 'monotonic', side_effect=range(7))
    def test_changed_identities_missing_counters_and_regression_break_cpu_intervals(self, _):
        self.tree.sample()
        self.child.create_time.return_value += 1
        self.assertIsNone(self.tree.sample()['cpu_percent'])
        self.root.cpu_times.return_value.user += 3
        self.child.cpu_times.return_value.user -= 1
        self.assertIsNone(self.tree.sample()['cpu_percent'])
        self.child.cpu_times.side_effect = psutil.AccessDenied(11)
        self.assertIsNone(self.tree.sample()['cpu_percent'])
        self.child.cpu_times.side_effect = None
        self.assertIsNone(self.tree.sample()['cpu_percent'])
        self.assertEqual(self.tree.sample()['cpu_percent'], 0)
        self.root.children.return_value = []
        self.assertIsNone(self.tree.sample()['cpu_percent'])

    @patch.object(psutil, 'virtual_memory', side_effect=OSError)
    def test_denied_counters_never_become_partial_totals(self, _):
        self.child.memory_full_info.side_effect = self.child.memory_info.side_effect = psutil.AccessDenied(11)
        self.child.num_fds.side_effect = self.child.num_handles.side_effect = NotImplementedError
        row = self.tree.sample()
        self.assertIsNone(row['memory_mib'])
        self.assertIsNone(row['handles'])
        self.assertIsNone(row['available_mib'])
        self.assertEqual(row['threads'], 12)

    def test_missing_process_or_failed_walk_invalidates_totals_and_cpu_history(self):
        self.tree.sample()
        self.child.is_running.return_value = False
        row = self.tree.sample()
        for key in ['processes', 'memory_mib', 'threads', 'handles', 'cpu_percent']:
            self.assertIsNone(row[key])
        self.root.children.side_effect = psutil.NoSuchProcess(10)
        self.assertIsNone(self.tree.sample()['processes'])
        self.root.children.side_effect = None
        self.child.is_running.return_value = True
        self.assertIsNone(self.tree.sample()['cpu_percent'])

    @patch.object(sys, 'platform', 'linux')
    def test_linux_checks_image_and_interrupts_only_one_live_web_process(self):
        fake = process(12, '/bin/other')
        fake.cmdline.return_value = ['WebKitWebProcess']
        gone = process(13)
        gone.cmdline.side_effect = psutil.NoSuchProcess(13)
        other = process(14, '/lib/WebKitWebProcess')
        self.root.children.return_value = [fake, gone, self.child, other]
        self.assertEqual(self.tree.kill_renderer(), 11)
        self.child.kill.assert_called_once_with()
        for proc in [fake, gone, other, self.root]:
            proc.kill.assert_not_called()

    @patch.object(sys, 'platform', 'win32')
    def test_windows_requires_exact_webview_renderer_role(self):
        image = r'C:\Runtime\MsEdgeWebView2.exe'
        gpu = process(12, image, '--type=gpu-process', '--type=renderer-other')
        other = process(13, 'other.exe', '--type=renderer')
        self.root.children.return_value = [gpu, other]
        self.assertIsNone(self.tree.kill_renderer())
        child = process(14, image, '--type=renderer')
        child.parents.return_value = [process(15), self.root]
        self.root.children.return_value.append(child)
        self.assertEqual(self.tree.kill_renderer(), 14)
        child.kill.assert_called_once_with()
        gpu.kill.assert_not_called()
        other.kill.assert_not_called()

    @patch.object(sys, 'platform', 'linux')
    def test_refuses_reparented_renderer_foreign_or_recycled_root(self):
        self.child.parents.return_value = [process(10)]
        with self.assertRaises(RuntimeError):
            self.tree.kill_renderer()
        self.child.parents.return_value = [self.root]
        self.root.ppid.return_value = 0
        with self.assertRaises(RuntimeError):
            self.tree.kill_renderer()
        self.root.ppid.return_value = os.getpid()
        self.root.is_running.return_value = False
        with self.assertRaises(RuntimeError):
            self.tree.kill_renderer()
        self.child.kill.assert_not_called()

    @patch.object(sys, 'platform', 'darwin')
    def test_does_not_probe_for_macos_renderers(self):
        self.assertFalse(metrics.renderer_supported())
        with self.assertRaises(RuntimeError):
            self.tree.kill_renderer()
        self.root.children.assert_not_called()


if __name__ == '__main__':
    unittest.main()
