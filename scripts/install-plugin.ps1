# Copies the factory plugin into the plugins of CodeAlta, removes there what the repository no longer has,
# and publishes the Factory service to $env:FACTORY_HOME\bin so the plugin can start it on demand; a running service
# is stopped first, and the plugin starts the new one when it needs it.
# The PowerShell twin of install-plugin.sh, for Windows (and PowerShell anywhere).
# Pass -PluginOnly to skip publishing the service.
# Afterwards, in a session of CodeAlta: alta plugin reload factory
param([switch]$PluginOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$userHome = if ($env:USERPROFILE) { $env:USERPROFILE } else { $HOME }
$plugins = if ($env:ALTA_PLUGINS) { $env:ALTA_PLUGINS } else { Join-Path $userHome '.alta/plugins' }
$target = Join-Path $plugins 'factory'
$source = Join-Path $root 'plugin/factory'

# The folder becomes what the repository has: files that are gone there go here too. The tests stay behind.
if (Test-Path $target) { Remove-Item -Recurse -Force $target }
New-Item -ItemType Directory -Force -Path $target | Out-Null
Get-ChildItem -Force -Path $source | Where-Object { $_.Name -ne 'tests' } | Copy-Item -Recurse -Force -Destination $target
Write-Host "Installed plugin to $target."

if (-not $PluginOnly) {
    $factoryHome = if ($env:FACTORY_HOME) { $env:FACTORY_HOME } else { Join-Path $userHome '.alta/factory' }
    $bin = Join-Path $factoryHome 'bin'
    # A running service keeps the old build and, on Windows, its files: it ends here, and the plugin starts the new one.
    $serviceFile = Join-Path $factoryHome 'service.json'
    # It is asked to end with its token; a process id alone is ended only when that process is the Factory service.
    if (Test-Path $serviceFile) {
        $service = Get-Content -Raw $serviceFile | ConvertFrom-Json
        $running = $service.processId
        $process = if ($running) { Get-Process -Id $running -ErrorAction SilentlyContinue }
        if ($process) {
            $asked = $false
            try {
                Invoke-WebRequest -Method Post -Uri ($service.url + '/stop') -Headers @{ Authorization = 'Bearer ' + $service.token } -TimeoutSec 5 -UseBasicParsing | Out-Null
                $asked = $true
            } catch { }
            if (-not $asked) {
                $command = (Get-CimInstance Win32_Process -Filter "ProcessId = $running" -ErrorAction SilentlyContinue).CommandLine
                if ($command -like '*Factory.Service*') { Stop-Process -Id $running; $asked = $true }
            }
            if ($asked) {
                if (-not $process.WaitForExit(15000)) { throw "The Factory service ($running) did not end; stop it on the settings page and run this again." }
                Write-Host "Stopped the running Factory service ($running)."
            }
        }
    }
    dotnet publish (Join-Path $root 'service/Factory.Service/Factory.Service.csproj') -c Release -o $bin --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
    Write-Host "Published Factory service to $bin."
}
Write-Host 'Now run in CodeAlta: alta plugin reload factory'
