#!/usr/bin/env bash
# Everything the repository checks: the scripts of the canvas, the Factory service, and the plugin together with it.
set -euo pipefail
cd "$(dirname "$0")/.."
for module in plugin/factory/ui/*.js; do node --check "$module"; done
for test in plugin/factory/tests/*.mjs; do node "$test"; done
dotnet test service/Factory.slnx
