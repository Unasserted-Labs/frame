"""Build a local development feed or assemble a complete feed from the CI matrix."""
from argparse import ArgumentParser
from pathlib import Path
from shutil import copyfile
from subprocess import check_output, run
from tempfile import TemporaryDirectory
from xml.etree import ElementTree
from zipfile import ZipFile

from packages import HOSTS, PROBE_VERSION, ROOT, VERSION, current_rid, local_version


def collect(platforms, assets):
    """Only take the named native outputs. Build all managed code from this checkout."""
    commit = check_output(["git", "rev-parse", "HEAD"], text=True, cwd=ROOT).strip()

    def take(project, rid, member):
        package_id = "UnassertedLabs." + project
        version = local_version(rid)
        matches = list(platforms.rglob(f"{package_id}.{version}.nupkg"))
        if len(matches) != 1:
            raise SystemExit(f"Expected one {package_id} {version} in {platforms}, found {len(matches)}")
        with ZipFile(matches[0]) as archive:
            meta = ElementTree.fromstring(archive.read(package_id + ".nuspec")).find("{*}metadata")
            repository = meta.find("{*}repository")
            if (meta.findtext("{*}id") != package_id or meta.findtext("{*}version") != version or
                    repository is None or repository.get("commit") != commit):
                raise SystemExit(f"Package identity or revision mismatch in {matches[0]}")
            payload = archive.read(member)
            if not payload:
                raise SystemExit(f"Empty native asset {member}")
            path = assets / member
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(payload)

    for rid, host in HOSTS.items():
        member = f"runtimes/{rid}/native/{host}"
        if rid == "osx-x64":
            # Xcode compiles one universal Mach-O on the Apple Silicon runner.
            target = assets / member
            target.parent.mkdir(parents=True, exist_ok=True)
            copyfile(assets / f"runtimes/osx-arm64/native/{host}", target)
        else:
            take("Frame.Native", rid, member)
    take("Frame.Tray", "osx-arm64", "tools/macos/frame_tray")


def pack(feed, version, probe, assets):
    projects = ["Frame", "Frame.AspNetCore", "Frame.Tray", "Frame.Desktop"]
    if not probe:
        projects.insert(1, "Frame.Native")
        projects.append("Frame.Templates")
    for project in projects:
        folder = ROOT / "templates" if project == "Frame.Templates" else ROOT / "src" / project
        flags = [f"-p:FrameRuntimeAssetsPath={assets}"] if assets else []
        run(["dotnet", "pack", str(folder / (project + ".csproj")), "-c", "Release", "-m:1",
             "-o", str(feed), f"-p:Version={version}", f"-p:FrameProbe={str(probe).lower()}", *flags],
            check=True, cwd=ROOT)
        package = feed / f"UnassertedLabs.{project}.{version}.nupkg"
        with ZipFile(package) as archive:
            if project != "Frame.Templates" and f"lib/net10.0/{project}.xml" not in archive.namelist():
                raise SystemExit(f"Missing IntelliSense file in {package.name}")
            if project == "Frame.Native" and assets:
                actual = {name for name in archive.namelist() if name.startswith("runtimes/")}
                expected = {f"runtimes/{rid}/native/{host}" for rid, host in HOSTS.items()}
                if actual != expected:
                    raise SystemExit(f"Unexpected runtime assets in {package.name}: {actual}")
    print(f"FRAME {version} built in {feed}")


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("feed", type=Path, nargs="?", default=ROOT / "artifacts/feed")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--probe", action="store_true", help="Package the isolated test provider")
    mode.add_argument("--platforms", type=Path, help="Directory containing all matrix development feeds")
    args = parser.parse_args()
    feed = args.feed.resolve()
    feed.mkdir(parents=True, exist_ok=True)
    if args.platforms:
        with TemporaryDirectory() as temp:
            collect(args.platforms, Path(temp))
            pack(feed, VERSION, False, Path(temp))
    else:
        pack(feed, PROBE_VERSION if args.probe else local_version(current_rid()), args.probe, None)
