"""Bundle a .NET publish directory. Sign locally by default, never upload implicitly."""
import argparse
import plistlib
import re
import shutil
import subprocess
import tempfile
import time
from pathlib import Path


def run(*command):
    subprocess.run(command, check=True)


def sign_code(identity, target, *options):
    signing = ["codesign", "--force", "--sign", identity]
    if identity == "-":
        signing.append("--timestamp=none")
    else:
        signing.extend(["--timestamp", "--options", "runtime"])
    # A hosted Mac's clock can jump mid-signature. Retry that one local operation
    # once. Developer ID builds must always succeed with a trusted timestamp.
    command = [*signing, *options, target]
    result = subprocess.run(command, stderr=subprocess.PIPE, text=True)
    if result.returncode:
        print(result.stderr, flush=True)
        if identity != "-" or "timestamps differ by" not in result.stderr:
            result.check_returncode()
        time.sleep(1)
        run(*command)


def stage_publish(source, contents, executable):
    # codesign treats every ordinary file in MacOS as nested native code.
    # Keep the paths expected by the apphost and by managed assembly probing
    # using only relative links within the bundle. Either directory may be
    # the base directory after the runtime resolves the entry assembly.
    resources = contents / "Resources"
    binaries = contents / "MacOS"
    binaries.mkdir(parents=True)
    shutil.copytree(source, resources, ignore=shutil.ignore_patterns("*.pdb"))
    for item in sorted(resources.iterdir()):
        native = binaries / item.name
        if item.is_file() and (item.name in (executable, "createdump", "frame_tray") or item.suffix == ".dylib"):
            item.rename(native)
            item.symlink_to(Path("../MacOS") / item.name)
            # ZIP distributions can lose executable mode bits.
            if item.name in (executable, "createdump", "frame_tray"):
                native.chmod(0o755)
        else:
            native.symlink_to(Path("../Resources") / item.name, target_is_directory=item.is_dir())
    return binaries


def bundle(args):
    source = args.publish.resolve(strict=True)
    target = args.app.absolute()
    if target.suffix != ".app" or target.exists() or target.resolve().is_relative_to(source):
        raise SystemExit("Select a new .app path outside the publish directory.")
    if not re.fullmatch(r"[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+", args.id):
        raise SystemExit("Use a reverse-DNS bundle identifier.")
    if not re.fullmatch(r"[0-9]+(?:\.[0-9]+){0,2}", args.version):
        raise SystemExit("Use a numeric version such as 1.0.0.")
    if (not args.exe or args.exe != Path(args.exe).name or not (source / args.exe).is_file()
            or not (source / "libframe_host.dylib").is_file()):
        raise SystemExit("Supply a published app host and its external libframe_host.dylib.")
    if args.notary_profile and args.identity == "-":
        raise SystemExit("Notarization needs a Developer ID Application signing identity.")

    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target.parent) as workspace:
        temp = Path(workspace)
        app = temp / target.name
        contents = app / "Contents"
        binaries = stage_publish(source, contents, args.exe)
        metadata = dict(CFBundleExecutable=args.exe, CFBundleIdentifier=args.id, CFBundleName=app.stem,
                        CFBundlePackageType="APPL", CFBundleVersion=args.version,
                        CFBundleShortVersionString=args.version, CFBundleInfoDictionaryVersion="6.0",
                        NSHighResolutionCapable=True, LSMinimumSystemVersion=args.minimum_system)
        (contents / "Info.plist").write_bytes(plistlib.dumps(metadata))
        entitlements = temp / "runtime.plist"
        entitlements.write_bytes(plistlib.dumps({"com.apple.security.cs.allow-jit": True}))
        for file in sorted(binaries.iterdir()):
            if not file.is_symlink() and file.name != args.exe:
                sign_code(args.identity, file)
        sign_code(args.identity, app, "--entitlements", entitlements)
        run("codesign", "--verify", "--deep", "--strict", "--verbose=2", app)
        if args.notary_profile:
            archive = temp / "submission.zip"
            run("ditto", "-c", "-k", "--keepParent", app, archive)
            run("xcrun", "notarytool", "submit", archive, "--keychain-profile", args.notary_profile, "--wait")
            run("xcrun", "stapler", "staple", app)
            run("xcrun", "stapler", "validate", app)
            run("spctl", "--assess", "--type", "execute", app)
        app.rename(target)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("publish", type=Path)
    parser.add_argument("app", type=Path)
    parser.add_argument("--exe", required=True)
    parser.add_argument("--id", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--minimum-system", default="15.0", help="Oldest macOS tested with your app and runtime")
    parser.add_argument("--identity", default="-", help="Developer ID Application identity, or - for local signing")
    parser.add_argument("--notary-profile", help="Submit to Apple using this saved keychain profile, then staple")
    bundle(parser.parse_args())
