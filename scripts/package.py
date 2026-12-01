"""Assemble CodeAlta's single-file source plugin and its canvas asset."""
from pathlib import Path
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
(package / 'plugin.cs').write_text('// Generated from src/*.cs by scripts/package.py.\n' + ''.join(sorted(imports)) + '\n' + '\n'.join(bodies))
copyfile(root / 'ui' / 'factory.js', package / 'ui' / 'factory.js')
with ZipFile(package.with_suffix('.zip'), 'w', compression=ZIP_DEFLATED) as archive:
    for name in ('plugin.cs', 'ui/factory.js'):
        # CodeAlta's incremental plugin build uses extracted source timestamps.
        archive.write(package / name, 'factory/' + name)
print(package.with_suffix('.zip'))
