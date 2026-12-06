#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
for module in ui/*.js; do node --check "$module"; done
node tests/learning-ui.mjs
node tests/i18n.mjs
node tests/attention.mjs
python3 scripts/package.py
# Compile the exact consolidated package used by the host together with the test driver.
dotnet build Factory.csproj -p:Tests=true -p:PackedSource=dist/factory/plugin.cs -p:NuGetAudit=false
dotnet bin/Debug/net11.0/Factory.dll
# The Factory service, and the factory-bridge plugin together with it.
dotnet test service/Factory.slnx
