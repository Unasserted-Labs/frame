"""Run on an isolated Xvfb display with python-xlib."""
from pathlib import Path
import subprocess
import sys
import time
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "benchmarks"))
from tray_driver import TrayDriver

driver = TrayDriver()
app = subprocess.Popen(["samples/Tray/bin/Release/net10.0/Tray"], text=True, stdout=subprocess.PIPE)
try:
    driver.open()
    time.sleep(.2)
    driver.review()
    time.sleep(.2)
    driver.quit()
    output, _ = app.communicate(timeout=10)
    assert app.returncode == 0 and {"Open", "Details"} <= set(output.splitlines()), output
    print("Primary click, context menu and exit verified")
finally:
    if app.poll() is None:
        app.kill()
        app.wait()
    driver.close()
