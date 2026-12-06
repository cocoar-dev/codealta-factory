"""Assemble CodeAlta's single-file source plugin and its canvas asset."""
from pathlib import Path
from xml.etree import ElementTree
from shutil import copyfile
from zipfile import ZipFile, ZIP_DEFLATED

root = Path(__file__).resolve().parents[1]
package = root / 'dist' / 'factory'
(package / 'ui').mkdir(parents=True, exist_ok=True)
imports = set()
bodies = []
for path in sorted((root / 'src').glob('*.cs')):
    lines = path.read_text().splitlines(keepends=True)
    while lines and (not lines[0].strip() or lines[0].startswith('using ')):
        line = lines.pop(0)
        if line.strip():
            imports.add(line)
    bodies.append(''.join(lines))
# The host restores plugin-private dependencies from file-based package directives.
# Assemblies the host provides, such as SQLite, are references, not packages.
refs = ElementTree.parse(root / 'Factory.csproj').findall('.//PackageReference')
directives = ''.join(f'#:package {ref.get("Include")}@{ref.get("Version")}\n' for ref in refs)
(package / 'plugin.cs').write_text(directives + '// Generated from src/*.cs by scripts/package.py.\n' + ''.join(sorted(imports)) + '\n' + '\n'.join(bodies))
assets = sorted((root / 'ui').glob('*.js'))
for asset in assets:
    copyfile(asset, package / 'ui' / asset.name)
with ZipFile(package.with_suffix('.zip'), 'w', compression=ZIP_DEFLATED) as archive:
    for name in ['plugin.cs', *('ui/' + asset.name for asset in assets)]:
        # CodeAlta's incremental plugin build uses extracted source timestamps.
        archive.write(package / name, 'factory/' + name)
print(package.with_suffix('.zip'))
