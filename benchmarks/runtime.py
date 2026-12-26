"""Run with a dedicated Linux display. Sample process trees using the same counters as both consumers."""
from bench_apps import sample, milliseconds, TICKS
from pathlib import Path
from statistics import median
from time import monotonic, sleep
import argparse
import gzip
import json
import os
import platform
import re
import subprocess
import tempfile

parser = argparse.ArgumentParser()
parser.add_argument('binary', type=Path)
parser.add_argument('--idle', type=float, default=5)
parser.add_argument('--cycles', type=int, default=3)
args = parser.parse_args()
exe = args.binary.resolve(strict=True)


def emit(phase, **data):
    print(json.dumps(dict(phase=phase, **data)), flush=True)


files = [p for p in exe.parent.rglob('*') if p.is_file()]
for category, match in [('engine', r'^(Frame(\..+)?\.dll|(lib)?frame_host\.(so|dll|dylib)|PhotinoX.*|WebView2Loader.dll)$'), ('total', '.*')]:
    selected = [p for p in files if re.fullmatch(match, p.name)]
    emit('distribution', category=category, extracted=sum(p.stat().st_size for p in selected),
         gzip=sum(len(gzip.compress(p.read_bytes(), mtime=0)) for p in selected))
emit('environment', os=platform.freedesktop_os_release()['PRETTY_NAME'], kernel=platform.release(),
     cpu=re.search(r'^model name\s*:\s*(.*)', Path('/proc/cpuinfo').read_text(), re.M)[1],
     ticks_per_second=TICKS, machine=platform.machine(), policy='framework-dependent Release')


def run(index, directory):
    env = dict(os.environ, HOME=directory, XDG_CONFIG_HOME=directory+'/config', XDG_CACHE_HOME=directory+'/cache')
    start = monotonic()
    proc = subprocess.Popen([exe], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            text=True, start_new_session=True, env=env)

    def receive(phase):
        line = proc.stdout.readline()
        if not line:
            raise RuntimeError(f'Process exited while expecting {phase}')
        msg = json.loads(line)
        assert msg.pop('phase') == phase
        return msg

    def command(name):
        proc.stdin.write(name + '\n')
        proc.stdin.flush()

    try:
        receive('background')
        emit('startup', run=index, ms=milliseconds(start))
        if index == 0:
            sleep(1)
            emit('no_window', **sample(proc.pid, args.idle))
        for cycle in range(args.cycles if index == 0 else 1):
            command('open')
            ready = receive('interactive')
            emit('interactive', run=index, cycle=cycle, since_launch_ms=milliseconds(start), **ready)
            times = receive('complete')['roundtrip_ms']
            assert len(times) == 100
            emit('interop', run=index, cycle=cycle, median_ms=median(times), samples=times)
            sleep(1)
            emit('active', run=index, cycle=cycle, **sample(proc.pid, args.idle))
            before = monotonic()
            command('close')
            receive('closed')
            emit('destroy', run=index, cycle=cycle, ms=milliseconds(before))
            sleep(1)
            emit('settled', run=index, cycle=cycle, **sample(proc.pid, args.idle))
        before = monotonic()
        command('exit')
        assert proc.wait(10) == 0
        emit('shutdown', run=index, ms=milliseconds(before))
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait()


with tempfile.TemporaryDirectory() as directory:
    run(0, directory)
    run(1, directory)
    run(2, directory)
