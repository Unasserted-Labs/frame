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


def verify_missing_host(here, sample, env, version):
    # A valid .NET RID that neither the local nor universal package ships.
    result = run(["dotnet", "publish", "-c", "Release", "-m:1", "-r", "linux-arm64",
                  "--self-contained", "false", "-p:UseAppHost=false", "-o", here / "missing",
                  f"-p:FrameVersion={version}"], cwd=sample, env=env, capture_output=True, text=True)
    if result.returncode == 0 or "FRAME001" not in result.stdout + result.stderr:
        raise SystemExit("Expected a diagnostic for the missing native host.\n" + result.stdout + result.stderr)


def verify_targets(here, sample, env):
    with ZipFile(here / f"UnassertedLabs.Frame.Native.{VERSION}.nupkg") as package:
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

    if (project / "frame.js").exists():
        raise SystemExit("HTML template must use the bridge from the restored package")
    bridge = (ROOT / "src/Frame/Frame.js").read_bytes()
    folders = (project / "bin/Release/net10.0", output)
    for folder in folders:
        script = folder / "frame.js"
        if script.read_bytes() != bridge:
            raise SystemExit(f"Incorrect packaged bridge in {folder}")
        # Same size and timestamp as a prior build. The SDK can skip copying it.
        stamp = script.stat()
        script.write_bytes(b" " * len(bridge))
        os.utime(script, ns=(stamp.st_atime_ns, stamp.st_mtime_ns))

    # Backdated edits to application-owned assets must also reach both outputs.
    assets = [project / name for name in ("index.html", "app.js")]
    for asset in assets:
        earlier = asset.stat().st_mtime - 86400
        asset.write_bytes(asset.read_bytes() + b"\n")
        os.utime(asset, (earlier, earlier))
    run([*publish, "--no-restore"], cwd=project, env=env, check=True)
    for folder in folders:
        if (folder / "frame.js").read_bytes() != bridge:
            raise SystemExit(f"Stale FRAME bridge in {folder}")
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


def verify_missing_frontend(here, output, app, env):
    # Omit only the entry script. The document and the FRAME bridge must still load.
    script = output / "app.js" if app == "FreshHtml" else next((output / "wwwroot/assets").glob("index-*.js"))
    backup = here / script.name
    script.rename(backup)
    try:
        failed = run(["dotnet", output / (app + ".dll"), "--smoke"], cwd=here, env=env,
                     capture_output=True, timeout=45)
        if failed.returncode != 1 or b"FrontendTimeout" not in failed.stderr:
            raise SystemExit(f"{app} did not detect a missing frontend script: {failed.returncode} {failed.stderr!r}")
        print(f"Verified {app} detects a missing frontend script")
    finally:
        backup.rename(script)


def verify_templates(here, env, version):
    # Keep the test install out of the developer's global template registry.
    isolated = dict(env, DOTNET_CLI_HOME=str(here / "cli"), DOTNET_GENERATE_ASPNET_CERTIFICATE="false")
    run(["dotnet", "new", "install", here / f"UnassertedLabs.Frame.Templates.{version}.nupkg"],
        cwd=here, env=isolated, check=True)
    for name in ("Html", "React"):
        app = "Fresh" + name
        run(["dotnet", "new", "frame-" + name.lower(), "-n", app], cwd=here, env=isolated, check=True)
        if "#if FRAME_DEVTOOLS" not in (here / app / "Program.cs").read_text(encoding="utf-8"):
            raise SystemExit(f"Template engine stripped debug controls from {app}")
        output = here / (app + "-publish")
        if name == "React":
            # Start from a fresh template with no dist or node_modules. Never
            # leave a Vite-only DLL for a later ordinary publish --no-build.
            run(["npm.cmd" if os.name == "nt" else "npm", "run", "dev", "--", "--smoke"],
                cwd=here / app, env=isolated, check=True, timeout=120)
            for folder in ("bin", "obj"):
                if (here / app / folder / "Debug/net10.0" / f"{app}.dll").exists():
                    raise SystemExit(f"Development build polluted {folder}/Debug")
            verify_react_publish(here / app, output, isolated)
        else:
            verify_html_publish(here / app, output, isolated)
        exe = app + (".exe" if os.name == "nt" else "")
        run([output / exe, "--smoke"], cwd=here, env=isolated, check=True, timeout=45)
        print(f"Started {app} from the template package")
        verify_missing_frontend(here, output, app, isolated)


def verify_declarations(here, env, version):
    if (here / "cache" / "unassertedlabs.frame.typescript").exists():
        raise SystemExit("The default consumers must not pull in the optional TypeScript package")
    project = here / "type consumer"
    shutil.copytree(ROOT / "tests/TypeScriptConsumer", project, ignore=shutil.ignore_patterns("bin", "obj"))
    run(["dotnet", "run", "-c", "Release", f"-p:FrameVersion={version}"], cwd=project, env=env, check=True)
    tsc = here / "FreshReact/node_modules/typescript/bin/tsc"
    run(["node", tsc, "--strict", "--target", "ES2022", "--noEmit", "check.ts", "frame.generated.d.ts"],
        cwd=project, env=env, check=True)
    print("Verified optional TypeScript declarations against a strict consumer")


def verify(args):
    feed = args.feed.resolve()
    universal = feed / f"UnassertedLabs.Frame.Native.{VERSION}.nupkg"
    version = VERSION if args.cross or universal.is_file() else local_version(current_rid())
    with TemporaryDirectory(prefix="FRAME package test ") as temp:
        # Reproduce extracting the CI artifact somewhere new. Exercise the
        # shipped configuration without writing user-level package settings.
        here = Path(temp)
        for package in feed.glob("*.nupkg"):
            shutil.copy2(package, here)
        shutil.copy2(feed / "NuGet.Config", here)
        sample = here / "consumer"
        shutil.copytree(ROOT / "tests/PackageConsumer", sample, ignore=shutil.ignore_patterns("bin", "obj"))
        env = dict(os.environ, NUGET_PACKAGES=str(here / "cache"), DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(here / "extracted"))
        verify_consumer(here, sample, env, version)
        verify_missing_host(here, sample, env, version)
        if args.cross:
            verify_targets(here, sample, env)
        if args.templates:
            verify_templates(here, env, version)
            verify_declarations(here, env, version)


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=ROOT / "artifacts/feed")
    parser.add_argument("--cross", action="store_true", help="Publish each RID from a combined feed")
    parser.add_argument("--templates", action="store_true", help="Build and run both project templates (requires npm)")
    verify(parser.parse_args())
