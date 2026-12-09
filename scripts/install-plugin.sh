#!/usr/bin/env bash
# Copies the factory plugin into the plugins of CodeAlta, removes there what the repository no longer has,
# and publishes the Factory service to $FACTORY_HOME/bin so the plugin can start it on demand.
# Pass --plugin-only to skip publishing the service.
# Afterwards, in a session of CodeAlta: alta plugin reload factory
set -euo pipefail
cd "$(dirname "$0")/.."
target="${ALTA_PLUGINS:-$HOME/.alta/plugins}/factory"
mkdir -p "$target"
rsync -a --delete --exclude tests plugin/factory/ "$target/"
echo "Installed plugin to $target."

if [[ "${1:-}" != "--plugin-only" ]]; then
  service_bin="${FACTORY_HOME:-$HOME/.alta/factory}/bin"
  dotnet publish service/Factory.Service/Factory.Service.csproj -c Release -o "$service_bin" --nologo -v q
  echo "Published Factory service to $service_bin."
fi
echo "Now run in CodeAlta: alta plugin reload factory"
