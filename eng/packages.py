"""Package identities for the production feed and the isolated test provider."""
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
VERSION = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
if not VERSION:
    raise RuntimeError("Set the FRAME package version in Directory.Build.props.")
PROBE_VERSION = VERSION + "-probe"
