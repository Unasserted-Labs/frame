"""Create a local feed. No publication or source registration."""
from pathlib import Path
from subprocess import run
import sys

root = Path(__file__).resolve().parents[1]
feed = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else root / 'artifacts/feed'
feed.mkdir(parents=True, exist_ok=True)
probe = '--probe' in sys.argv
version = '0.1.0-dev.6' + ('-probe' if probe else '')
projects = ['Frame', 'Frame.AspNetCore', 'Frame.Tray', 'Frame.Desktop']
if not probe:
    projects.insert(1, 'Frame.PhotinoX')
for project in projects:
    run(['dotnet', 'pack', str(root / 'src' / project / (project + '.csproj')),
         '-c', 'Release', '-m:1', '-o', str(feed), f'-p:Version={version}', f'-p:FrameProbe={str(probe).lower()}'], check=True, cwd=root)
    if not (feed / f'UnassertedLabs.{project}.{version}.nupkg').is_file():
        raise SystemExit('Missing expected package for ' + project)
