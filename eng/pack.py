"""Create a local feed. No publication or source registration."""
from argparse import ArgumentParser
from pathlib import Path
from subprocess import run
from zipfile import ZipFile

from packages import PROBE_VERSION, ROOT, VERSION

parser = ArgumentParser(description=__doc__)
parser.add_argument("feed", type=Path, nargs="?", default=ROOT / "artifacts/feed")
parser.add_argument("--probe", action="store_true", help="Package the test backend instead of the native host")
args = parser.parse_args()
feed = args.feed.resolve()
feed.mkdir(parents=True, exist_ok=True)
version = PROBE_VERSION if args.probe else VERSION
projects = ['Frame', 'Frame.AspNetCore', 'Frame.Tray', 'Frame.Desktop']
if not args.probe:
    projects.insert(1, 'Frame.Native')
for project in projects:
    run(['dotnet', 'pack', str(ROOT / 'src' / project / (project + '.csproj')),
         '-c', 'Release', '-m:1', '-o', str(feed), f'-p:Version={version}', f'-p:FrameProbe={str(args.probe).lower()}'], check=True, cwd=ROOT)
    package = feed / f'UnassertedLabs.{project}.{version}.nupkg'
    with ZipFile(package) as archive:
        # Check the actual package rather than just the project output directory.
        if f"lib/net10.0/{project}.xml" not in archive.namelist():
            raise SystemExit(f"Missing IntelliSense file in {package.name}")
