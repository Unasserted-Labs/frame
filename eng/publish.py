"""Publish the verified, complete FRAME feed and confirm the files served by NuGet."""
from argparse import ArgumentParser
from io import BytesIO
import os
from pathlib import Path
import subprocess
import time
from urllib.error import HTTPError
from urllib.request import urlopen
from xml.etree import ElementTree
from zipfile import ZipFile

from packages import HOSTS, VERSION

# Dependencies first. These are the only packages the release job may upload.
IDS = ['UnassertedLabs.Frame' + suffix for suffix in (
    '', '.Tray', '.Native', '.Overlay', '.AspNetCore', '.TypeScript', '.Desktop', '.Templates')]


def validate(feed, version, commit):
    if version != VERSION:
        raise SystemExit('Release version differs from Directory.Build.props')
    packages = {name: feed / f'{name}.{version}.nupkg' for name in IDS}
    if set(feed.glob('*.nupkg')) != set(packages.values()):
        raise SystemExit('Expected the eight universal packages at the requested version')
    for name, path in packages.items():
        with ZipFile(path) as package:
            metadata = ElementTree.fromstring(package.read(name + '.nuspec')).find('{*}metadata')
            repository = metadata.find('{*}repository')
            if (metadata.findtext('{*}id') != name or metadata.findtext('{*}version') != version or
                    repository is None or repository.get('commit') != commit or
                    repository.get('url') != 'https://github.com/Unasserted-Labs/frame'):
                raise SystemExit(f'Wrong identity, version or commit in {path.name}')
            for dep in metadata.iterfind('.//{*}dependency'):
                if dep.get('id', '').startswith('UnassertedLabs.Frame') and (
                        dep.get('id') not in IDS[:IDS.index(name)] or dep.get('version') != version):
                    raise SystemExit(f'Unexpected FRAME dependency in {path.name}')
            if name.endswith('.Native'):
                for rid, host in HOSTS.items():
                    package.getinfo(f'runtimes/{rid}/native/{host}')
            if name.endswith('.Tray'):
                package.getinfo('tools/macos/frame_tray')
            if name.endswith('.Templates'):
                for kind in ('Html', 'React'):
                    pin = ElementTree.fromstring(package.read(f'content/{kind}/FrameVersion.props'))
                    if pin.findtext('PropertyGroup/FrameVersion') != version:
                        raise SystemExit(f'Incorrect {kind} starter version')
    return packages


def available(name, version, path):
    url = f'https://api.nuget.org/v3-flatcontainer/{name}/{version}/{path.name}'.lower()
    try:
        with urlopen(url, timeout=30) as response:
            data = response.read()
    except HTTPError as error:
        if error.code == 404:
            return False
        raise
    # NuGet signs packages. Check all original entries and reject unrelated duplicates.
    with ZipFile(BytesIO(data)) as remote, ZipFile(path) as local:
        if (set(remote.namelist()) - {'.signature.p7s'} != set(local.namelist()) or
                any(remote.read(item) != local.read(item) for item in local.namelist())):
            raise SystemExit(f'NuGet already has different contents for {path.name}')
    return True


def publish(packages, version):
    key = os.environ.pop('NUGET_API_KEY', '')
    if not key:
        raise SystemExit('Configure NUGET_API_KEY or NuGet Trusted Publishing with NUGET_USER, then rerun this job.')
    for name, path in packages.items():
        if available(name, version, path):
            print('Already published and verified', path.name, flush=True)
            continue
        result = subprocess.run(['dotnet', 'nuget', 'push', path, '--api-key', key,
                                 '--source', 'https://api.nuget.org/v3/index.json'])
        if result.returncode:
            # Avoid including the argument list (a credential) in an exception.
            raise SystemExit(f'NuGet upload failed for {path.name}')


def confirm(packages, version):
    pending = packages.copy()
    for _ in range(40):
        for name, path in list(pending.items()):
            if available(name, version, path):
                print('Verified public package', path.name, flush=True)
                del pending[name]
        if not pending:
            return
        time.sleep(15)
    raise SystemExit('Still waiting for NuGet indexing: ' + ', '.join(pending))


if __name__ == '__main__':
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('feed', type=Path)
    parser.add_argument('version')
    parser.add_argument('commit')
    parser.add_argument('--publish', action='store_true')
    args = parser.parse_args()
    packages = validate(args.feed, args.version, args.commit)
    print(f'Validated {len(packages)} packages for {args.commit}', flush=True)
    if args.publish:
        publish(packages, args.version)
        confirm(packages, args.version)
