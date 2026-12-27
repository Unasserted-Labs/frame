"""Package identities for the release, local and isolated probe feeds."""
from pathlib import Path
from subprocess import check_output
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
VERSION = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
if not VERSION:
    raise RuntimeError("Set the FRAME package version in Directory.Build.props.")

HOSTS = {
    "linux-x64": "libframe_host.so",
    "win-x64": "frame_host.dll",
    "osx-arm64": "libframe_host.dylib",
    "osx-x64": "libframe_host.dylib",
}


def current_rid():
    return check_output(["dotnet", "msbuild", "src/Frame/Frame.csproj", "-nologo",
                         "-getProperty:NETCoreSdkRuntimeIdentifier"], cwd=ROOT, text=True).strip().splitlines()[-1]


def local_version(rid):
    # NuGet caches by ID + version, regardless of which feed supplied the package.
    return VERSION + ("-" if "-" in VERSION else "-local-") + rid


PROBE_VERSION = local_version("probe")
