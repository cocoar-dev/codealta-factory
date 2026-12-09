#!/usr/bin/env bash
# Copies the factory plugin into the plugins of CodeAlta, removes there what the repository no longer has,
# and publishes the Factory service to $FACTORY_HOME/bin so the plugin can start it on demand; a running service is
# stopped first, and the plugin starts the new one when it needs it.
# Pass --plugin-only to skip publishing the service.
# Afterwards, in a session of CodeAlta: alta plugin reload factory
set -euo pipefail
cd "$(dirname "$0")/.."
target="${ALTA_PLUGINS:-$HOME/.alta/plugins}/factory"
mkdir -p "$target"
rsync -a --delete --exclude tests plugin/factory/ "$target/"
echo "Installed plugin to $target."

if [[ "${1:-}" != "--plugin-only" ]]; then
  factory_home="${FACTORY_HOME:-$HOME/.alta/factory}"
  service_bin="$factory_home/bin"
  # A running service keeps the old build: it ends here, and the plugin starts the new one when it needs it.
  if [[ -f "$factory_home/service.json" ]]; then
    pid=$(sed -n 's/.*"processId": *\([0-9][0-9]*\).*/\1/p' "$factory_home/service.json")
    if [[ -n "$pid" ]] && kill "$pid" 2>/dev/null; then
      for _ in $(seq 50); do kill -0 "$pid" 2>/dev/null || break; sleep 0.2; done
      echo "Stopped the running Factory service ($pid)."
    fi
  fi
  dotnet publish service/Factory.Service/Factory.Service.csproj -c Release -o "$service_bin" --nologo -v q
  echo "Published Factory service to $service_bin."
fi
echo "Now run in CodeAlta: alta plugin reload factory"
