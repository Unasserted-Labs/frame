"""Build the platform host or macOS status item companion."""
from pathlib import Path
from subprocess import check_output, run
import os
import platform
import shlex
import sys

src = Path(__file__).resolve().parents[1] / 'native'
out = Path(sys.argv[1]).resolve()
if sys.platform == 'linux':
    # WebKit is loaded by frame_open. Keep -z defs so stray direct calls
    # outside the lazy API table fail at link time.
    flags = check_output(['pkg-config', '--cflags', 'gtk+-3.0',
                          'webkit2gtk-4.1 >= 2.40', 'libnotify'], text=True)
    libs = check_output(['pkg-config', '--libs', 'gtk+-3.0', 'libnotify'], text=True)
    run(['cc', '-std=c11', '-O2', '-fPIC', '-fvisibility=hidden', '-shared',
         '-Wl,-z,defs', '-o', out, src / 'linux.c', *shlex.split(flags),
         *shlex.split(libs), '-ldl'], check=True)
elif sys.platform == 'darwin':
    flags = ['xcrun', 'clang', '-fobjc-arc', '-fblocks', '-O2', '-fvisibility=hidden',
             '-arch', 'arm64', '-arch', 'x86_64', '-mmacosx-version-min=12.0',
             '-framework', 'AppKit', '-framework', 'Foundation',
             '-framework', 'UserNotifications', '-o', out]
    if out.name == 'frame_tray':
        run([*flags, src / 'macos-tray.m'], check=True)
    else:
        run([*flags, '-dynamiclib', '-framework', 'WebKit', '-framework', 'CoreFoundation',
             '-install_name', '@rpath/' + out.name, src / 'macos.m'], check=True)
    run(['xcrun', 'lipo', out, '-verify_arch', 'arm64', 'x86_64'], check=True)
elif sys.platform == 'win32':
    sdk = Path(sys.argv[2]).resolve() / 'build/native'
    arch = 'arm64' if platform.machine().lower() == 'arm64' else 'x64'
    vswhere = Path(os.environ['ProgramFiles(x86)']) / 'Microsoft Visual Studio/Installer/vswhere.exe'
    vs = check_output([vswhere, '-latest', '-products', '*', '-requires',
                       'Microsoft.VisualStudio.Component.VC.Tools.x86.x64',
                       '-property', 'installationPath', '-utf8'], encoding='utf8').strip()
    if not vs:
        sys.exit('Install Visual Studio Desktop development with C++ and a Windows SDK.')
    bat = Path(vs) / 'Common7/Tools/VsDevCmd.bat'
    build = out.parent / 'build.cmd'
    build.write_text(f'@call "{bat}" -no_logo -arch={arch} || exit /b 1\n'
                     f'cl /nologo /std:c++20 /utf-8 /EHsc /O2 /MT /LD /I"{sdk}/include" '
                     f'"{src}/windows.cpp" "{sdk}/{arch}/WebView2LoaderStatic.lib" '
                     f'/link /OUT:"{out}" user32.lib gdi32.lib ole32.lib oleaut32.lib '
                     'shell32.lib shlwapi.lib version.lib advapi32.lib uuid.lib\n')
    run(['cmd.exe', '/d', '/c', build.name], cwd=out.parent, check=True)
else:
    sys.exit('No native host for ' + sys.platform)
