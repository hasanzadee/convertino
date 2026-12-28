#!/usr/bin/env python3
"""Writes nuget-sources.json, the packages a Flatpak build may not download itself. Run it after changing a PackageReference:
     python3 packaging/linux/flatpak/nuget-sources.py
Needs the .NET 10 SDK. Every package is restored into a temporary folder for x64 and arm64, and hashed."""
import hashlib, json, pathlib, subprocess, tempfile

here = pathlib.Path(__file__).resolve().parent
project = here.parents[2] / 'src' / 'Convertino.Linux'
# the SDK in the Flatpak brings its own of these, in its own version
ours = ('microsoft.netcore.app.', 'microsoft.aspnetcore.app.')


def restore(rid, arch, folder):
    subprocess.run(['dotnet', 'restore', str(project), '-r', rid, f'-p:ConvertinoArch={arch}', '--packages', folder, '--force', '-v', 'q'], check=True)
    found = {}
    for p in sorted(pathlib.Path(folder).glob('*/*/*.nupkg')):
        name, version = p.parts[-3], p.parts[-2]
        if not name.startswith(ours):
            found[p.name] = (f'https://api.nuget.org/v3-flatcontainer/{name}/{version}/{p.name}', hashlib.sha512(p.read_bytes()).hexdigest())
    return found


with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as x, tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as a:
    x64, arm = restore('linux-x64', 'x64', x), restore('linux-arm64', 'arm64', a)
sources = []
for f in sorted(x64.keys() | arm.keys()):
    url, sha = x64.get(f) or arm[f]
    one = {'type': 'file', 'url': url, 'sha512': sha, 'dest': 'nuget-sources', 'dest-filename': f}
    if (f in x64) != (f in arm):
        one['only-arches'] = ['x86_64' if f in x64 else 'aarch64']
    sources.append(one)
(here / 'nuget-sources.json').write_text(json.dumps(sources, indent=4) + '\n', newline='\n')
print(len(sources), 'packages')
