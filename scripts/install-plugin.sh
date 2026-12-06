#!/usr/bin/env bash
# Copies the factory plugin into the plugins of CodeAlta and removes there what the repository no longer has.
# Afterwards, in a session of CodeAlta: alta plugin reload factory
set -euo pipefail
cd "$(dirname "$0")/.."
target="${ALTA_PLUGINS:-$HOME/.alta/plugins}/factory"
mkdir -p "$target"
rsync -a --delete --exclude tests plugin/factory/ "$target/"
echo "Installed to $target. Now run in CodeAlta: alta plugin reload factory"
