<#
.SYNOPSIS
    Przygotowuje infrastrukturę Fabryki poprawek ręcznie: sieć fabryka-net, obrazy workera i proxy oraz kontener proxy.
.DESCRIPTION
    To samo robi koordynator przy pierwszym uruchomieniu backendu kontenerowego (FactoryNetwork.cs); skrypt służy do ćwiczeń
    i diagnozy. Wymaga podmana (docker nie jest używany): podman machine start.
#>
[CmdletBinding()]
param(
    [string]$Network = 'fabryka-net',
    [string]$WorkerImage = 'contoso/copilot-worker',
    [string]$ProxyImage = 'contoso/fabryka-proxy',
    [string]$ProxyContainer = 'p4-proxy'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')

function Invoke-Step {
    param([Parameter(Mandatory)][string]$Description, [Parameter(Mandatory)][scriptblock]$Command)
    Write-Host "• $Description"
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "Nie powiodło się: $Description (kod $LASTEXITCODE)" }
}

podman network exists $Network
if ($LASTEXITCODE -ne 0) {
    Invoke-Step "sieć $Network (--internal: bez wyjścia na świat)" { podman network create --internal $Network | Out-Null }
}

# Zawsze build: bez zmian w kontekście warstwy idą z cache, a po zmianie (allow-lista, NuGet.Config) obraz nie zostaje stary.
Invoke-Step "obraz $WorkerImage" { podman build -t $WorkerImage (Join-Path $repoRoot 'src\P4.Worker') }
Invoke-Step "obraz $ProxyImage" { podman build -t $ProxyImage (Join-Path $repoRoot 'infra\p4\proxy') }

podman container exists $ProxyContainer
if ($LASTEXITCODE -eq 0) {
    $containerImage = (podman inspect --format '{{.Image}}' $ProxyContainer).Trim()
    $currentImage = (podman image inspect --format '{{.Id}}' $ProxyImage).Trim()
    if ($containerImage -ne $currentImage) {
        Invoke-Step "proxy $ProxyContainer ze starszego obrazu: usunięcie" { podman rm -f $ProxyContainer | Out-Null }
    }
}

podman container exists $ProxyContainer
if ($LASTEXITCODE -ne 0) {
    # Proxy jest w dwóch sieciach, a DNS sieci --internal odpowiada NXDOMAIN na nazwy zewnętrzne (kolejność w resolv.conf
    # nie jest stała), więc squid dostaje resolver sieci podman jawnie: P4_DNS -> dns_nameservers (start-proxy.sh).
    $resolver = (podman run --rm --network podman --entrypoint cat $ProxyImage /etc/resolv.conf |
            Select-String -Pattern '^\s*nameserver\s+(\S+)').Matches[0].Groups[1].Value
    if (-not $resolver) { throw 'Nie znaleziono resolvera w sieci podman.' }
    Invoke-Step "proxy $ProxyContainer (resolver $resolver)" {
        podman run -d --name $ProxyContainer --network $Network --network podman --dns $resolver -e "P4_DNS=$resolver" $ProxyImage | Out-Null
    }
}
else {
    podman start $ProxyContainer | Out-Null
}

Write-Host "Gotowe: sieć $Network, proxy $ProxyContainer na http://${ProxyContainer}:3128 (allow-lista: infra/p4/proxy/allowed-domains.txt)."
