#!/usr/bin/env bash
# Copies the factory-bridge plugin into the plugins of CodeAlta and removes there what the repository no longer has.
# Afterwards, in a session of CodeAlta: alta plugin reload factory-bridge
set -euo pipefail
cd "$(dirname "$0")/.."
target="${ALTA_PLUGINS:-$HOME/.alta/plugins}/factory-bridge"
mkdir -p "$target"
rsync -a --delete --exclude tests plugin/factory-bridge/ "$target/"
echo "Installed to $target. Now run in CodeAlta: alta plugin reload factory-bridge"
