[CmdletBinding()]
param(
	[string]$Model
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'P0.Start.csproj'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$clientArgs = @('run', '--project', $project, '--', '--wszystkie', '--openrouter')
if ($Model) { $clientArgs += @('--model', $Model) }

Push-Location $repoRoot
try { dotnet @clientArgs }
finally { Pop-Location }
if ($LASTEXITCODE -ne 0) { throw "Przykład zakończył pracę (kod $LASTEXITCODE)." }
