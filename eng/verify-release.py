"""Exercise a portable app upgrade and rollback in a disposable install directory."""
from argparse import ArgumentParser
from hashlib import sha256
import os
from pathlib import Path
import shutil
from subprocess import run
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from packages import HOSTS, ROOT, VERSION, current_rid, local_version

PREVIOUS = "0.1.0-dev.21"


def publish(work, feed, rid, version, local):
    if not (feed / f"UnassertedLabs.Frame.Desktop.{version}.nupkg").is_file():
        version = local
    project = work / "consumer"
    shutil.copytree(ROOT / "tests/ReleaseConsumer", project, ignore=shutil.ignore_patterns("bin", "obj"))
    page = project / "index.html"
    page.write_text(page.read_text(encoding="utf-8").replace("$FRAME_VERSION", version), encoding="utf-8")
    output = work / "publish"
    run(["dotnet", "publish", "-c", "Release", "-m:1", "-r", rid, "--self-contained", "false",
         "--source", feed, "-o", output, f"-p:FrameVersion={version}"], cwd=project, check=True,
        env=dict(os.environ, NUGET_PACKAGES=str(work / "cache")))

    # Check transitive assets against the actual archives before retaining the publish.
    members = {"Frame": ["buildTransitive/frame.js"], "Frame.Desktop": [],
               "Frame.Native": [f"runtimes/{rid}/native/{HOSTS[rid]}"], "Frame.Tray": []}
    if rid.startswith("osx-"):
        members["Frame.Tray"].append("tools/macos/frame_tray")
    for name, assets in members.items():
        with ZipFile(feed / f"UnassertedLabs.{name}.{version}.nupkg") as package:
            for member in [f"lib/net10.0/{name}.dll", *assets]:
                if (output / Path(member).name).read_bytes() != package.read(member):
                    raise SystemExit(f"Published {member} does not match {version}")
    return version, output, manifest(output)


def manifest(directory):
    return {file.relative_to(directory): sha256(file.read_bytes()).digest()
            for file in directory.rglob("*") if file.is_file()}


def activate(staged, expected, installed):
    # Only swap whole test directories. Never merge or delete paths from a real installation.
    if manifest(staged) != expected:
        return False
    retired = staged.parent / "retired"
    if installed.exists():
        installed.rename(retired)
    try:
        staged.rename(installed)
    except OSError:
        if retired.exists():
            retired.rename(installed)
        raise
    return True


def verify(here, previous_feed, feed):
    rid = current_rid()
    previous = publish(here / "previous", previous_feed, rid, PREVIOUS, f"{PREVIOUS}-{rid}")
    current = publish(here / "current", feed, rid, VERSION, local_version(rid))
    installed = here / "installed app"
    executable = installed / ("ReleaseConsumer.exe" if os.name == "nt" else "ReleaseConsumer")
    profile = here / "user history.txt"
    history = "Saved note 文書\n".encode()
    profile.write_bytes(history)

    def install(release, damage=False):
        version, source, expected = release
        with TemporaryDirectory(dir=here) as temp:
            staged = shutil.copytree(source, Path(temp) / "staged")
            if damage:
                bridge = staged / "frame.js"
                bridge.write_bytes(b" " * bridge.stat().st_size)
            accepted = activate(staged, expected, installed)
            if damage and accepted:
                raise SystemExit(f"Accepted a damaged {version} bridge")
            if not damage and not accepted:
                raise SystemExit(f"Staged files differ from the retained {version} publish")

    def launch(release, step):
        nonlocal history
        version, _, expected = release
        if manifest(installed) != expected:
            raise SystemExit(f"Installed files differ from the retained {version} publish")
        run([executable, profile], cwd=here, check=True, timeout=45)
        history += (version + "\n").encode()
        if profile.read_bytes() != history:
            raise SystemExit(f"Profile was lost or changed by {version}")
        print(f"Verified {step} with FRAME {version} and the saved user history")

    install(previous)
    launch(previous, "installation")
    install(current, damage=True)
    launch(previous, "relaunch after a rejected update")
    install(current)
    launch(current, "upgrade")
    install(previous)
    launch(previous, "rollback")
    shutil.rmtree(installed)
    if profile.read_bytes() != history:
        raise SystemExit("Removal changed user data")


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--previous", type=Path, required=True, help=f"Trusted {PREVIOUS} feed")
    parser.add_argument("--feed", type=Path, default=ROOT / "artifacts/feed")
    args = parser.parse_args()
    with TemporaryDirectory(prefix="FRAME release ") as temp:
        verify(Path(temp), args.previous.resolve(), args.feed.resolve())
