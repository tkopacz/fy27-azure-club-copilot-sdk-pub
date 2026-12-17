[CmdletBinding()]
param(
	[ValidateRange(1, 65535)][int]$Port = 4400,
	[Alias('Tryb')][ValidateSet('empty', 'coding-agent')][string]$Mode = 'empty',
	[switch]$OpenRouter,
	[string]$Model
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'P0.Start.csproj'
$dll = Join-Path $PSScriptRoot 'bin\Debug\net10.0\P0.Start.dll'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

# Sprawdzenie portu przed startem pozwala wykryć już działający serwer.
$probe = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
try { $probe.Start() } finally { $probe.Stop() }

dotnet build $project --nologo
if ($LASTEXITCODE -ne 0) { throw 'Budowanie P0.Start nie powiodło się.' }

$token = [guid]::NewGuid().ToString('N')
$start = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
$start.UseShellExecute = $false
$start.RedirectStandardInput = $true
$start.WorkingDirectory = $repoRoot
$start.ArgumentList.Add($dll)
$start.ArgumentList.Add('serwer')
$start.ArgumentList.Add('--port')
$start.ArgumentList.Add([string]$Port)
$start.Environment['P0_TOKEN'] = $token
$server = [System.Diagnostics.Process]::Start($start)
if ($null -eq $server) { throw 'Nie udało się uruchomić serwera.' }

$previousToken = $env:P0_TOKEN
try {
	$ready = $false
	$deadline = [DateTime]::UtcNow.AddSeconds(30)
	while ([DateTime]::UtcNow -lt $deadline) {
		if ($server.HasExited) { throw "Serwer zakończył pracę (kod $($server.ExitCode))." }
		$connection = [System.Net.Sockets.TcpClient]::new()
		try {
			$connection.Connect('127.0.0.1', $Port)
			$ready = $true
			break
		}
		catch [System.Net.Sockets.SocketException] { Start-Sleep -Milliseconds 200 }
		finally { $connection.Dispose() }
	}
	if (-not $ready) { throw 'Serwer nie zaczął nasłuchiwać w ciągu 30 sekund.' }

	$env:P0_TOKEN = $token
	$clientArgs = @($dll, '--runtime', 'serwer', '--tryb', $Mode, '--demo', '--port', "$Port")
	if ($OpenRouter) { $clientArgs += '--openrouter' }
	if ($Model) { $clientArgs += @('--model', $Model) }
	Push-Location $repoRoot
	try { dotnet @clientArgs }
	finally { Pop-Location }
	if ($LASTEXITCODE -ne 0) { throw "Klient zakończył pracę (kod $LASTEXITCODE)." }
}
finally {
	$env:P0_TOKEN = $previousToken
	if (-not $server.HasExited) {
		$server.StandardInput.WriteLine('')
		if (-not $server.WaitForExit(10000)) {
			$server.Kill($true)
			$server.WaitForExit()
			Write-Warning 'Serwer nie zatrzymał się poprawnie; zakończono jego drzewo procesów.'
		}
	}
	$server.Dispose()
}
