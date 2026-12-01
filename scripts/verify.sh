#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
node --check ui/factory.js
python3 scripts/package.py
# Compile the exact consolidated package used by the host together with the test driver.
dotnet build Factory.csproj -p:Tests=true -p:PackedSource=dist/factory/plugin.cs -p:NuGetAudit=false
dotnet bin/Debug/net10.0/Factory.dll
