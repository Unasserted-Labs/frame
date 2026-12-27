"""Exercise the AppKit status item, web panel and owner disconnect."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parents[2]


def run(*args, **options):
    return subprocess.run(args, check=True, cwd=root, text=True, timeout=60, **options)


with tempfile.TemporaryDirectory() as temp:
    companion = Path(temp) / 'frame_tray'
    run(sys.executable, 'eng/native.py', companion)
    # Only EOF follows registration, just as when the parent is killed.
    start = json.dumps(['start', 'FRAME', 'F', '1', 'Launch', 'Quit']) + '\n'
    disconnected = run(companion, input=start, stdout=subprocess.PIPE)
    if disconnected.stdout.strip() != 'ready 0':
        raise RuntimeError(f'Unbundled helper did not register: {disconnected.stdout!r}')

    # A synchronous menu must unwind on pipe loss without a user click.
    menu = json.dumps(['menu', '00']) + '\n'
    tracking = run(companion, input=start + menu, stdout=subprocess.PIPE)
    if tracking.stdout.strip() != 'ready 0':
        raise RuntimeError(f'Unexpected events during menu disconnect: {tracking.stdout!r}')

    controls = Path(temp) / 'controls'
    run('xcrun', 'clang', '-fobjc-arc', '-fblocks', '-mmacosx-version-min=12.0',
        '-framework', 'AppKit', '-framework', 'Foundation', '-framework', 'UserNotifications',
        '-framework', 'WebKit', '-framework', 'CoreFoundation', '-o', controls, 'tests/native/macos.m')
    result = run(controls, stdout=subprocess.PIPE)
    print(result.stdout)
    run(controls, '--modal-stop')
    events = result.stdout.splitlines()
    if not any(line.startswith('activate ') for line in events):
        raise RuntimeError('Missing status item bounds')
    for event in ['refresh 1', 'action 2 1', 'closed 2', 'invoke 0',
                  'AppKit tray, flyout, storage and quit checks passed']:
        if events.count(event) != 1:
            raise RuntimeError(f'Expected exactly one {event!r} event')
