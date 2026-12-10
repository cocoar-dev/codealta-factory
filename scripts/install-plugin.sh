#!/usr/bin/env bash
# Installs the plugin and the service of this checkout, as `codealta-factory install` of the released tool does: it
# builds the tool from the source and runs it. The plugin goes into the plugins of CodeAlta ($ALTA_PLUGINS, else
# ~/.alta/plugins), the service into $FACTORY_HOME/bin (else ~/.alta/factory/bin); a running service is stopped first.
# Pass --plugin-only to install only the plugin.
# Afterwards, in a session of CodeAlta: alta plugin reload factory
set -euo pipefail
cd "$(dirname "$0")/.."
build=()
if [[ "${1:-}" == "--plugin-only" ]]; then build=(-p:WithoutServicePayload=true); fi
dotnet run --project service/Factory.Installer -c Release -v q "${build[@]}" -- install "$@"
