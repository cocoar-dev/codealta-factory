# Installs the plugin and the service of this checkout, as `codealta-factory install` of the released tool does: it
# builds the tool from the source and runs it. The PowerShell twin of install-plugin.sh, for Windows (and PowerShell
# anywhere). Pass -PluginOnly to install only the plugin.
# Afterwards, in a session of CodeAlta: alta plugin reload factory
param([switch]$PluginOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'service/Factory.Installer'
if ($PluginOnly) {
    dotnet run --project $project -c Release -v q -p:WithoutServicePayload=true -- install --plugin-only
} else {
    dotnet run --project $project -c Release -v q -- install
}
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
