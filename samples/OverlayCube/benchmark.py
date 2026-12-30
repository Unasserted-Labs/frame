"""Fresh processes, balanced order, identical geometry and presentation settings."""
import argparse
import json
from pathlib import Path
from statistics import median
from subprocess import check_output

parser = argparse.ArgumentParser()
parser.add_argument("--seconds", type=int, default=10)
parser.add_argument("--pairs", type=int, default=6)
parser.add_argument("--output", type=Path, default=Path("measurements.json"))
args = parser.parse_args()
if args.pairs < 2 or args.seconds < 2 or args.pairs % 2:
    parser.error("Use an even number of pairs >= 2 and at least two seconds per run")
dll = Path(__file__).resolve().parent / "bin/Release/net10.0/OverlayCube.dll"
rows = []
for pair in range(args.pairs):
    for overlay in ((False, True) if pair % 2 == 0 else (True, False)):
        command = ["dotnet", str(dll), "--seconds", str(args.seconds)]
        if not overlay:
            command.append("--bare")
        output = check_output(command, text=True, timeout=args.seconds + 60)
        r = json.loads(output.strip().splitlines()[-1])
        if r["overlay"] != overlay or r["calls"] < (args.seconds * 2 if overlay else 0):
            raise RuntimeError("Overlay health check failed")
        if rows and any(r[k] != rows[0][k] for k in ("width", "height", "Adapter", "mode")):
            raise RuntimeError("Surface or adapter changed")
        rows.append(dict(pair=pair+1, **r))
        print(rows[-1], flush=True)
        args.output.write_text(json.dumps(rows, indent=2) + "\n")
for key in ("fps", "p50", "p95", "p99"):
    a, b = [median(r[key] for r in rows if r["overlay"] == flag) for flag in (False, True)]
    print(f"{key}: bare {a:.3f}, overlay {b:.3f}, change {(b/a-1)*100:+.2f}%")
changes = []
for i in range(0, len(rows), 2):
    bare, hud = sorted(rows[i:i+2], key=lambda row: row["overlay"])
    changes.append(hud["fps"] / bare["fps"] - 1)
print(f"Median within-pair FPS change: {median(changes):+.1%}")
