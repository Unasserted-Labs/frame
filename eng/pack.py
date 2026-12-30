"""Build a local development feed or assemble a complete feed from the CI matrix."""
from argparse import ArgumentParser
from pathlib import Path
from subprocess import check_output, run
from tempfile import TemporaryDirectory
from xml.etree import ElementTree
from zipfile import ZipFile

from packages import HOSTS, PROBE_VERSION, ROOT, VERSION, current_rid, local_version


def collect(platforms, assets):
    """Only take the named native outputs. Build all managed code from this checkout."""
    commit = check_output(["git", "rev-parse", "HEAD"], text=True, cwd=ROOT).strip()

    def take(project, rid, member, destination=None):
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
            path = assets / (destination or member)
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(payload)

    for rid, host in HOSTS.items():
        # One universal Mach-O from the Apple Silicon runner covers both Mac RIDs.
        source = "osx-arm64" if rid == "osx-x64" else rid
        take("Frame.Native", source, f"runtimes/{source}/native/{host}", f"runtimes/{rid}/native/{host}")
    take("Frame.Tray", "osx-arm64", "tools/macos/frame_tray")


def pack(feed, version, probe, assets):
    projects = ["Frame", "Frame.AspNetCore", "Frame.Tray", "Frame.Desktop"]
    if not probe:
        config = feed / "NuGet.Config"
        template = (ROOT / "eng/NuGet.Config.in").read_bytes()
        for existing in feed.iterdir():
            if existing.name.lower() == "nuget.config" and (existing != config or existing.read_bytes() != template):
                raise SystemExit(f"Refusing to replace {existing}. Choose a separate feed directory.")
        projects.insert(1, "Frame.Native")
        projects.append("Frame.Overlay")
        projects.append("Frame.TypeScript")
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
            if project == "Frame.Templates":
                paths = sorted(name for name in archive.namelist() if name.endswith("/StarterRecovery.cs"))
                expected = [f"content/{kind}/StarterRecovery.cs" for kind in ("Html", "React")]
                if paths != expected:
                    raise SystemExit(f"Unexpected recovery example paths in {package.name}: {paths}")
            if project == "Frame.Native" and assets:
                actual = {name for name in archive.namelist() if name.startswith("runtimes/")}
                expected = {f"runtimes/{rid}/native/{host}" for rid, host in HOSTS.items()}
                if actual != expected:
                    raise SystemExit(f"Unexpected runtime assets in {package.name}: {actual}")
    if not probe:
        config.write_bytes(template)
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
