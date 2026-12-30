"""Build offline UI, compile GLSL, and build the .NET sample on its target OS."""
from pathlib import Path
from subprocess import run
import os, shutil, hashlib, urllib.request
os.chdir(Path(__file__).parent)
npm = shutil.which("npm")
run([npm, "ci"], cwd="ui", check=True)
run([npm, "run", "build"], cwd="ui", check=True)
logo = Path("dist/branding.png")
if not logo.exists():
    urllib.request.urlretrieve("https://raw.githubusercontent.com/ahwootech/brutal-branding/main/LOGO_BRUTAL_WHT.png", logo)
if hashlib.sha256(logo.read_bytes()).hexdigest() != "59768c2ab60fc835af29b1d686e5a76604e959fb4e84adf2bfb7fd26e7355d0c":
    raise ValueError("Unexpected BRUTAL logo")
run(["node", "ui/logo.cjs", logo], check=True)
for ext in ("vert", "frag"):
    shader = "cube." + ext
    run(["glslangValidator", "-V", shader, "-o", shader + ".spv"], check=True)
run(["dotnet", "build", "-c", "Release"], check=True)
