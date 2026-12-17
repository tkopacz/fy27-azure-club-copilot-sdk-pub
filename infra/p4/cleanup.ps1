<#
.SYNOPSIS
    Usuwa kontenery workerów Fabryki poprawek (w-<id>, w-<id>-relay), proxy i sieć fabryka-net. Cudzych kontenerów nie rusza.
.DESCRIPTION
    Odpowiednik polecenia: dotnet run --project src/P4.Factory -- sprzatnij. Obrazy zostają (szybszy kolejny start);
    -Obrazy usuwa także contoso/copilot-worker i contoso/fabryka-proxy.
#>
[CmdletBinding()]
param(
    [string]$Network = 'fabryka-net',
    [string]$ProxyContainer = 'p4-proxy',
    [switch]$Obrazy
)

$names = @(podman ps -a --format '{{.Names}}') | Where-Object { $_ -match '^w-[0-9a-f]{4}(-relay)?$' }
$toRemove = @(@($names) + @($ProxyContainer) | Where-Object { $_ })
if ($toRemove) { podman rm -f @toRemove | Out-Null }
podman network exists $Network
if ($LASTEXITCODE -eq 0) { podman network rm $Network | Out-Null }
if ($Obrazy) { podman rmi -f contoso/copilot-worker contoso/fabryka-proxy 2>$null | Out-Null }

Write-Host "Usunięto kontenery: $($toRemove -join ', '); sieć $Network."
