"""Interrupt only the isolated recovery app's child renderers."""
from pathlib import Path
import os
import subprocess
import sys
import tempfile

import psutil


def interrupt(app):
    instance = psutil.Process(app.pid)
    renderers = []
    for child in instance.children(recursive=True):
        try:
            if sys.platform == "linux":
                # The kernel truncates process names at 15 characters.
                command = child.cmdline()
                if command and Path(command[0]).name == "WebKitWebProcess":
                    renderers.append(child)
            elif child.name().lower() == "msedgewebview2.exe" and "--type=renderer" in child.cmdline():
                renderers.append(child)
        except psutil.NoSuchProcess:
            continue
    if not renderers:
        raise RuntimeError("No renderer found below the isolated recovery app")
    for renderer in renderers:
        try:
            if instance in renderer.parents():
                renderer.kill()
        except psutil.NoSuchProcess:
            continue


if sys.platform not in ("win32", "linux"):
    raise SystemExit("Requires a Windows or Linux desktop")
exe = Path(__file__).parent / "Recovery/bin/Release/net10.0" / ("Recovery.exe" if sys.platform == "win32" else "Recovery")
with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as profile:
    if sys.platform == "win32":
        env = dict(os.environ, WEBVIEW2_USER_DATA_FOLDER=profile)
    else:
        env = dict(os.environ, XDG_DATA_HOME=profile, XDG_CACHE_HOME=profile)
    with subprocess.Popen([exe, "--interrupt"], env=env, stdout=subprocess.PIPE, text=True) as process:
        try:
            for line in process.stdout:
                print(line, end="", flush=True)
                if line.strip() == "Renderer ready for test":
                    interrupt(process)
            if process.wait(timeout=15):
                raise RuntimeError("Renderer failed to recover")
        finally:
            if process.poll() is None:
                process.kill()
