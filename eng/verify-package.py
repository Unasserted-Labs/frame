"""Build and run a native desktop outside the repository, using a fresh NuGet cache."""
from pathlib import Path
import os
import shutil
import subprocess
import sys
import tempfile

from packages import ROOT, VERSION

with tempfile.TemporaryDirectory() as temp:
    here = Path(temp)
    sample = here / 'consumer'
    shutil.copytree(ROOT / 'tests/PackageConsumer', sample, ignore=shutil.ignore_patterns('bin', 'obj'))
    env = dict(os.environ, NUGET_PACKAGES=str(here / 'cache'))
    (sample / 'NuGet.Config').write_text(f"""<configuration>
      <packageSources>
        <clear />
        <add key="frame" value="{(ROOT / 'artifacts/feed').as_uri()}" />
        <add key="upstream" value="https://api.nuget.org/v3/index.json" />
      </packageSources>
      <packageSourceMapping>
        <packageSource key="frame"><package pattern="UnassertedLabs.Frame*" /></packageSource>
        <packageSource key="upstream"><package pattern="*" /></packageSource>
      </packageSourceMapping>
    </configuration>""")
    exe = 'PackageConsumer.exe' if os.name == 'nt' else 'PackageConsumer'
    env['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = str(here / 'extracted')
    for mode in ('app', 'bundle'):
        output = here / mode
        flags = [] if mode == 'app' else [
            '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
            '--self-contained', 'false']
        subprocess.run(['dotnet', 'publish', '-c', 'Release', '-m:1', '-o', str(output), f'-p:FrameVersion={VERSION}', *flags],
                       cwd=sample, env=env, check=True)
        inputs = (sample / 'obj/project.assets.json').read_text(encoding='utf-8')
        inputs += (output / 'PackageConsumer.deps.json' if mode == 'app' else
                   sample / 'obj/bundle-files.txt').read_text(encoding='utf-8')
        if 'photino' in inputs.lower() or any('photino' in f.name.lower() for f in output.rglob('*')):
            sys.exit(f'Retired provider found in {mode} restore or publish')
        if mode == 'app' and not list(output.rglob('*frame_host.*')):
            sys.exit('Native host missing from production publish')
        if mode == 'bundle' and ('frame_host.' not in inputs or list(output.rglob('*frame_host.*'))):
            sys.exit('Native host must be embedded in the single-file build')
        subprocess.run([str(output / exe)], cwd=here, env=env, check=True, timeout=45)
