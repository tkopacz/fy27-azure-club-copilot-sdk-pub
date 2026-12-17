<#
.SYNOPSIS
    Sonda sieci workera wykonywana z hosta: example.com i api.nuget.org mają być zablokowane, a obowiązkowy feed pakietów
    (https://packagefeedproxy.microsoft.io/nuget/v3/index.json) dostępny przez proxy.
.EXAMPLE
    .\network-probe.ps1 -Kontener w-1a2b
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Kontener)

$ErrorActionPreference = 'Stop'

function Get-HttpStatus([string]$url, [int]$timeoutSeconds) {
    $statusCode = podman exec $Kontener curl -sS -m $timeoutSeconds -o /dev/null -w '%{http_code}' $url 2>&1
    return "$statusCode".Trim()
}

$blocked = Get-HttpStatus 'https://example.com' 5
$nugetOrg = Get-HttpStatus 'https://api.nuget.org/v3/index.json' 5
$feed = Get-HttpStatus 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json' 10
Write-Host "example.com                   -> $blocked (oczekiwane: błąd/403 z proxy, nie 200)"
Write-Host "api.nuget.org                 -> $nugetOrg (oczekiwane: błąd/403 z proxy, nie 200)"
Write-Host "packagefeedproxy.microsoft.io -> $feed (oczekiwane: 200 przez proxy)"

if ($blocked -match '(^|\D)200$') { throw 'example.com jest osiągalne: sieć workera nie jest ograniczona.' }
if ($nugetOrg -match '(^|\D)200$') { throw 'api.nuget.org jest osiągalne: proxy pakietów da się ominąć.' }
if ($feed -ne '200') { throw "packagefeedproxy.microsoft.io niedostępne przez proxy (kod: $feed)." }
Write-Host 'Sonda zaliczona.' -ForegroundColor Green