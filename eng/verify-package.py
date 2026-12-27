"""Exercise clean package consumers, project templates and optional cross-publishes."""
from argparse import ArgumentParser
import os
from pathlib import Path
import shutil
import sys
from subprocess import run
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from packages import HOSTS, ROOT, VERSION, current_rid, local_version


def verify_consumer(here, sample, env, version):
    exe = "PackageConsumer.exe" if os.name == "nt" else "PackageConsumer"
    for mode in ("app", "bundle"):
        output = here / mode
        flags = [] if mode == "app" else [
            "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
            "--self-contained", "false"]
        run(["dotnet", "publish", "-c", "Release", "-m:1", "-o", output, f"-p:FrameVersion={version}", *flags],
            cwd=sample, env=env, check=True)
        inputs = (sample / "obj/project.assets.json").read_text(encoding="utf-8")
        inputs += (output / "PackageConsumer.deps.json" if mode == "app" else
                   sample / "obj/bundle-files.txt").read_text(encoding="utf-8")
        if "photino" in inputs.lower() or any("photino" in f.name.lower() for f in output.rglob("*")):
            raise SystemExit(f"Retired provider found in {mode} restore or publish")
        if mode == "app" and not list(output.rglob("*frame_host.*")):
            raise SystemExit("Native host missing from production publish")
        if mode == "bundle" and ("frame_host." not in inputs or list(output.rglob("*frame_host.*"))):
            raise SystemExit("Native host must be embedded in the single-file build")
        for name in ("FRAME.txt", "WebView2-LICENSE.txt", "WebView2-NOTICE.txt"):
            if not (output / "licenses" / name).is_file():
                raise SystemExit(f"Missing license {name} in {mode}")
        if sys.platform == "darwin" and not os.access(output / "frame_tray", os.X_OK):
            raise SystemExit(f"Missing executable macOS menu helper in {mode}")
        run([output / exe], cwd=here, env=env, check=True, timeout=45)


def verify_targets(here, sample, env, feed):
    with ZipFile(feed / f"UnassertedLabs.Frame.Native.{VERSION}.nupkg") as package:
        for rid, host in HOSTS.items():
            output = here / rid
            run(["dotnet", "publish", "-c", "Release", "-m:1", "-r", rid, "--self-contained", "false",
                 "-o", output, f"-p:FrameVersion={VERSION}"], cwd=sample, env=env, check=True)
            hosts = list(output.rglob("*frame_host.*"))
            if hosts != [output / host] or hosts[0].read_bytes() != package.read(f"runtimes/{rid}/native/{host}"):
                raise SystemExit(f"Incorrect native assets in {rid} publish")
            if (output / "frame_tray").is_file() != rid.startswith("osx-"):
                raise SystemExit(f"Incorrect macOS menu helper selection for {rid}")
            print(f"Published {rid} with matching native assets")


def verify_html_publish(project, output, env):
    publish = ["dotnet", "publish", "-c", "Release", "-m:1", "-o", output]
    run(publish, cwd=project, env=env, check=True)

    # Extracting an updated script from a package can preserve an older timestamp.
    assets = [project / name for name in ("index.html", "frame.js", "app.js")]
    for asset in assets:
        earlier = asset.stat().st_mtime - 86400
        asset.write_bytes(asset.read_bytes() + b"\n")
        os.utime(asset, (earlier, earlier))
    run([*publish, "--no-restore"], cwd=project, env=env, check=True)
    for folder in (project / "bin/Release/net10.0", output):
        for asset in assets:
            if (folder / asset.name).read_bytes() != asset.read_bytes():
                raise SystemExit(f"Stale HTML asset {asset.name} in {folder}")


def verify_react_publish(project, output, env):
    # Compile the consumer-facing declarations with the generated project's tsc.
    shutil.copyfile(ROOT / "tests/templates/check-bridge.ts", project / "check-bridge.ts")
    with (project / "main.tsx").open("a", encoding="utf-8") as source:
        source.write('\nimport "./check-bridge";\n')

    public = project / "public"
    public.mkdir(exist_ok=True)
    help_file = public / "help.txt"
    help_file.write_text("edition-1", encoding="utf-8")
    run(["dotnet", "build", "-c", "Release", "-m:1"], cwd=project, env=env, check=True)
    built = project / "bin/Release/net10.0/wwwroot"
    if (built / "help.txt").read_text(encoding="utf-8") != "edition-1":
        raise SystemExit("Initial React build did not copy its public asset")

    published = output / "wwwroot"
    publish = ["dotnet", "publish", "-c", "Release", "--no-restore", "-m:1", "-o", output]
    help_file.write_text("edition-2", encoding="utf-8")
    run(publish, cwd=project, env=env, check=True)
    for folder in (built, published):
        if (folder / "help.txt").read_text(encoding="utf-8") != "edition-2":
            raise SystemExit(f"Stale React asset in {folder}")
        (folder / "unrelated.txt").touch()

    help_file.unlink()
    run(publish, cwd=project, env=env, check=True)
    for folder in (built, published):
        if (folder / "help.txt").exists() or not (folder / "unrelated.txt").exists():
            raise SystemExit(f"Incorrect React asset cleanup in {folder}")


def verify_templates(here, env, feed, version):
    # Keep the test install out of the developer's global template registry.
    isolated = dict(env, DOTNET_CLI_HOME=str(here / "cli"), DOTNET_GENERATE_ASPNET_CERTIFICATE="false")
    run(["dotnet", "new", "install", feed / f"UnassertedLabs.Frame.Templates.{version}.nupkg"],
        cwd=here, env=isolated, check=True)
    for name in ("Html", "React"):
        app = "Fresh" + name
        run(["dotnet", "new", "frame-" + name.lower(), "-n", app], cwd=here, env=isolated, check=True)
        output = here / (app + "-publish")
        if name == "React":
            verify_react_publish(here / app, output, isolated)
        else:
            verify_html_publish(here / app, output, isolated)
        exe = app + (".exe" if os.name == "nt" else "")
        run([output / exe, "--smoke"], cwd=here, env=isolated, check=True, timeout=45)
        print(f"Started {app} from the template package")


def verify(args):
    feed = args.feed.resolve()
    universal = feed / f"UnassertedLabs.Frame.Native.{VERSION}.nupkg"
    version = VERSION if args.cross or universal.is_file() else local_version(current_rid())
    with TemporaryDirectory() as temp:
        here = Path(temp)
        sample = here / "consumer"
        shutil.copytree(ROOT / "tests/PackageConsumer", sample, ignore=shutil.ignore_patterns("bin", "obj"))
        env = dict(os.environ, NUGET_PACKAGES=str(here / "cache"), DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(here / "extracted"))
        (here / "NuGet.Config").write_text(f"""<configuration>
          <packageSources>
            <clear />
            <add key="frame" value="{feed.as_uri()}" />
            <add key="upstream" value="https://api.nuget.org/v3/index.json" />
          </packageSources>
          <packageSourceMapping>
            <packageSource key="frame"><package pattern="UnassertedLabs.Frame*" /></packageSource>
            <packageSource key="upstream"><package pattern="*" /></packageSource>
          </packageSourceMapping>
        </configuration>""", encoding="utf-8")
        verify_consumer(here, sample, env, version)
        if args.cross:
            verify_targets(here, sample, env, feed)
        if args.templates:
            verify_templates(here, env, feed, version)


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=ROOT / "artifacts/feed")
    parser.add_argument("--cross", action="store_true", help="Publish each RID from a combined feed")
    parser.add_argument("--templates", action="store_true", help="Build and run both project templates (requires npm)")
    verify(parser.parse_args())
