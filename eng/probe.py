"""Exercise an unchanged application entry point with FRAME's CI-only runtime."""
from pathlib import Path
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parents[1]
with tempfile.TemporaryDirectory() as temp:
    feed = Path.cwd() / ".frame/feed"
    output = Path(temp) / "app"
    subprocess.run([sys.executable, root / "eng/pack.py", feed, "--probe"], check=True)
    project, dll, launch = sys.argv[1:]
    subprocess.run(["dotnet", "publish", project, "-m:1", "-c", "Release", "-o", output,
                    "-p:PublishSingleFile=false", "-p:FrameVersion=0.1.0-dev.7-probe",
                    ], check=True)
    deps = (output / (dll + ".deps.json")).read_text()
    if "photino" in deps.lower() or any("photino" in p.name.lower() for p in output.rglob("*")):
        sys.exit("Provider leaked into consumer")
    run = subprocess.run(["dotnet", output / (dll + ".dll"), "--window"],
                         input=launch + "\n", text=True, stdout=subprocess.PIPE, timeout=30, check=True)
    if "FRAME_PROBE_MOUNTED" not in run.stdout.splitlines():
        sys.exit("No acknowledgment of mounted command")
    print("Provider-free packaged application answered mounted")
