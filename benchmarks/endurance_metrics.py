"""Resource samples and renderer interruption for one isolated endurance run."""
import os
from pathlib import PurePosixPath, PureWindowsPath
import sys
from time import monotonic

import psutil

from compare import MEMORY


MIB = 1024 ** 2
UNAVAILABLE = (psutil.Error, OSError, AttributeError, NotImplementedError)


def _read(counter):
    # Read whole sums independently. A denied PSS query must neither undercount
    # memory nor discard a valid thread count or CPU interval.
    try:
        return counter()
    except UNAVAILABLE:
        return None


def _memory(proc):
    info = proc.memory_full_info() if MEMORY == 'pss' else proc.memory_info()
    return getattr(info, MEMORY)


def _ticks(processes):
    ticks = {}
    for proc in processes:
        cpu = proc.cpu_times()
        ticks[proc.pid, proc.create_time()] = cpu.user + cpu.system
    return ticks


def renderer_supported():
    # WKWebView services may be OS-owned and shared outside this process tree.
    return sys.platform in ('linux', 'win32')


def _renderer(child):
    if sys.platform == 'linux':
        # Linux truncates the process name. Validate argv[0] against the image.
        command = child.cmdline()
        return (command and PurePosixPath(command[0]).name == 'WebKitWebProcess'
                and PurePosixPath(child.exe()).name == 'WebKitWebProcess')
    return (PureWindowsPath(child.exe()).name.lower() == 'msedgewebview2.exe'
            and '--type=renderer' in child.cmdline())


class ProcessTree:
    def __init__(self, pid):
        # Keep the original psutil identity. Never attach to a recycled root PID.
        self._root = _read(lambda: psutil.Process(pid))
        self._previous = None
        self._stamp = None

    def sample(self):
        previous, start = self._previous, self._stamp
        self._previous = None
        row = dict(memory_kind=MEMORY, memory_mib=None, processes=None, cpu_percent=None,
                   handles=None, threads=None,
                   available_mib=_read(lambda: psutil.virtual_memory().available / MIB))
        root = self._root
        if root is None:
            return row
        try:
            processes = [root, *root.children(recursive=True)]
            self._stamp = monotonic()
            ticks = _read(lambda: _ticks(processes))
            memory = _read(lambda: sum(_memory(p) for p in processes) / MIB)
            handles = _read(lambda: sum(p.num_handles() if sys.platform == 'win32' else p.num_fds()
                                        for p in processes))
            threads = _read(lambda: sum(p.num_threads() for p in processes))
            if any(not p.is_running() or p.status() == psutil.STATUS_ZOMBIE for p in processes):
                return row
        except UNAVAILABLE:
            return row
        row.update(memory_mib=memory, processes=len(processes), handles=handles, threads=threads)
        self._previous = ticks
        if previous and ticks and previous.keys() == ticks.keys() and self._stamp > start:
            deltas = [value - previous[key] for key, value in ticks.items()]
            if min(deltas) >= 0:
                row['cpu_percent'] = 100 * sum(deltas) / (self._stamp - start)
        return row

    def kill_renderer(self):
        """Interrupt one renderer, or return None while the engine starts."""
        if not renderer_supported():
            raise RuntimeError('Renderer interruption is unsupported on this platform')
        root = self._root
        if root is None or not root.is_running() or root.ppid() != os.getpid():
            raise RuntimeError('The original benchmark child is no longer running')
        for child in root.children(recursive=True):
            try:
                if not _renderer(child) or not child.is_running():
                    continue
                if root not in child.parents() or not root.is_running():
                    raise RuntimeError('Renderer is no longer in the benchmark tree')
                # psutil.kill checks the original PID and creation time again.
                child.kill()
                return child.pid
            except psutil.NoSuchProcess:
                continue
        return None
