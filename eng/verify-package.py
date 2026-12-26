"""Build and run a native desktop outside the repository, using a fresh NuGet cache."""
from pathlib import Path
import os
import shutil
import subprocess
import tempfile

root = Path(__file__).resolve().parents[1]
with tempfile.TemporaryDirectory() as temp:
    here = Path(temp)
    sample = here / 'consumer'
    shutil.copytree(root / 'tests/PackageConsumer', sample, ignore=shutil.ignore_patterns('bin', 'obj'))
    env = dict(os.environ, NUGET_PACKAGES=str(here / 'cache'))
    (sample / 'NuGet.Config').write_text(f"""<configuration>
      <packageSources>
        <clear />
        <add key="frame" value="{(root / 'artifacts/feed').as_uri()}" />
        <add key="upstream" value="https://api.nuget.org/v3/index.json" />
      </packageSources>
      <packageSourceMapping>
        <packageSource key="frame"><package pattern="UnassertedLabs.Frame*" /></packageSource>
        <packageSource key="upstream"><package pattern="*" /></packageSource>
      </packageSourceMapping>
    </configuration>""")
    subprocess.run(['dotnet', 'publish', '-c', 'Release', '-m:1', '-o', str(here / 'app')],
                   cwd=sample, env=env, check=True)
    graph = (here / 'app/PackageConsumer.deps.json').read_text()
    if 'photino' in graph.lower() or any('photino' in f.name.lower() for f in (here / 'app').rglob('*')):
        sys.exit('Retired provider found in production publish')
    if not list((here / 'app').rglob('*frame_host.*')):
        sys.exit('Native host missing from production publish')
    exe = 'PackageConsumer.exe' if os.name == 'nt' else 'PackageConsumer'
    subprocess.run([str(here / 'app' / exe)], cwd=here, env=env, check=True, timeout=45)
