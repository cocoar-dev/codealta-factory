#!/usr/bin/env bash
# Everything the repository checks: the scripts of the canvas, the Factory service, and the plugin together with it.
set -euo pipefail
cd "$(dirname "$0")/.."
# As modules, read from standard input: node --check on a .js file with imports, outside a package of type module,
# reports no syntax error.
for module in plugin/factory/ui/*.js; do node --input-type=module --check < "$module"; done
for test in plugin/factory/tests/*.mjs; do node "$test"; done
dotnet test service/Factory.slnx
