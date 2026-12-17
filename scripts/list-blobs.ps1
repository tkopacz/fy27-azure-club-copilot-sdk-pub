<#
.SYNOPSIS
  Wypisuje bloby kontenera w lokalnym Azurite (List Blobs z podpisem SharedKey).
.EXAMPLE
  .\scripts\list-blobs.ps1 -Prefiks sesje/contoso/
#>
param(
    [string] $Container = 'zgloszenia',
    [string] $Prefiks = '',
    [string] $Endpoint = 'http://127.0.0.1:10000/devstoreaccount1'
)

$ErrorActionPreference = 'Stop'

# Publiczne konto deweloperskie Azurite (to nie jest sekret - jest opisane w dokumentacji Azurite).
$account = 'devstoreaccount1'
$key = [Convert]::FromBase64String('Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==')
$apiVersion = '2021-08-06'
$date = [DateTime]::UtcNow.ToString('R')

$canonicalHeaders = "x-ms-date:$date`nx-ms-version:$apiVersion"
$canonicalResource = "/$account/$account/$Container"
$queryParams = [ordered]@{ comp = 'list'; restype = 'container'; prefix = $Prefiks }
$canonicalQuery = ($queryParams.GetEnumerator() | Sort-Object Name | ForEach-Object { "`n$($_.Name):$($_.Value)" }) -join ''
$stringToSign = "GET`n`n`n`n`n`n`n`n`n`n`n`n$canonicalHeaders`n$canonicalResource$canonicalQuery"

$hmac = [System.Security.Cryptography.HMACSHA256]::new($key)
$signature = [Convert]::ToBase64String($hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes($stringToSign)))

$url = "$Endpoint/$Container`?restype=container&comp=list&prefix=$([uri]::EscapeDataString($Prefiks))"
$response = Invoke-RestMethod -Uri $url -Headers @{
    'x-ms-date'     = $date
    'x-ms-version'  = $apiVersion
    'Authorization' = "SharedKey ${account}:$signature"
}

# Invoke-RestMethod zwraca XML jako [xml] (czasem z BOM na poczatku tekstu).
if ($response -is [string]) { $response = [xml] $response.TrimStart([char]0xFEFF) }
$blobs = @($response.EnumerationResults.Blobs.Blob)
foreach ($blob in $blobs) {
    if ($null -ne $blob.Name) {
        '{0,8}  {1}' -f $blob.Properties.'Content-Length', $blob.Name
    }
}
