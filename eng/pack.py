"""Create a local feed. No publication or source registration."""
from pathlib import Path
from subprocess import run
import sys

root = Path(__file__).resolve().parents[1]
feed = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else root / 'artifacts/feed'
feed.mkdir(parents=True, exist_ok=True)
for project in ('Frame', 'Frame.PhotinoX', 'Frame.AspNetCore', 'Frame.Tray'):
    run(['dotnet', 'pack', str(root / 'src' / project / (project + '.csproj')),
         '-c', 'Release', '-m:1', '-o', str(feed)], check=True, cwd=root)
    if not (feed / f'UnassertedLabs.{project}.0.1.0-dev.4.nupkg').is_file():
        raise SystemExit('Missing expected package for ' + project)
