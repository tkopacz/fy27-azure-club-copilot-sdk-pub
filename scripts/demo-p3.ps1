<#
.SYNOPSIS
  Scenariusz 5.6 przykładu 3 ("Sesja, która przeżywa proces") od początku do końca.

.DESCRIPTION
  Azurite -> instancja A (:5001) -> rozmowa i zgoda na zwrot -> kill -9 instancji A -> instancja B (:5002, host AHP :7400)
  -> wznowienie sesji ("Na czym skończyliśmy?") -> 403 dla innego klienta -> konsultant L2 przez AHP dodaje notatkę
  -> bloby sessionFs w Azurite -> usunięcie sesji. Na końcu wypisuje kryteria akceptacji 5.9.
  Wymaga zalogowanego Copilota (prawdziwy model), podmana/dockera (Azurite), Node 22+ dla klienta AHP.

.EXAMPLE
  .\scripts\demo-p3.ps1
  .\scripts\demo-p3.ps1 -ZatrzymajAzurite
#>
[CmdletBinding()]
param(
    [int] $PortA = 5001,
    [int] $PortB = 5002,
    [int] $PortAhp = 7400,
    [switch] $SkipBuild,
    [switch] $Telemetria,
    [switch] $ZatrzymajAzurite
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$projectDir = Join-Path $repoRoot 'src\P3.Tickets'
$dll = Join-Path $projectDir 'bin\Debug\net10.0\P3.Tickets.dll'
$outputDir = Join-Path $repoRoot 'out\p3'
$urlA = "http://localhost:$PortA"
$urlB = "http://localhost:$PortB"
$results = [System.Collections.Generic.List[object]]::new()
$processes = @{}

function Write-Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }
function Write-Info($text) { Write-Host "   $text" }
function Add-Result($number, $description, [bool] $ok, $evidence) {
    $results.Add([pscustomobject]@{ Nr = $number; Opis = $description; Status = $(if ($ok) { 'OK' } else { 'BŁĄD' }); Dowod = $evidence })
    Write-Host ("   [{0}] {1}: {2}" -f $(if ($ok) { 'OK' } else { 'BŁĄD' }), $description, $evidence) -ForegroundColor $(if ($ok) { 'Green' } else { 'Red' })
}

function Invoke-Api([string] $method, [string] $url, $session, $body = $null) {
    $requestParams = @{ Method = $method; Uri = $url; WebSession = $session; SkipHttpErrorCheck = $true; StatusCodeVariable = 'statusCode'; TimeoutSec = 240 }
    if ($null -ne $body) { $requestParams.Body = ($body | ConvertTo-Json -Compress); $requestParams.ContentType = 'application/json; charset=utf-8' }
    $content = Invoke-RestMethod @requestParams
    [pscustomobject]@{ StatusCode = $statusCode; Body = $content }
}

function New-WebSession() { [Microsoft.PowerShell.Commands.WebRequestSession]::new() }

function Connect-User($baseUrl, $user) {
    $session = New-WebSession
    $null = Invoke-WebRequest -Uri "$baseUrl/zaloguj?u=$user" -WebSession $session -MaximumRedirection 5
    $session
}

function Wait-Instance($baseUrl, [int] $seconds = 60) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        try { if ((Invoke-WebRequest -Uri "$baseUrl/zdrowie" -TimeoutSec 2 -SkipHttpErrorCheck).StatusCode -eq 200) { return } } catch { }
        Start-Sleep -Milliseconds 500
    }
    throw "Instancja $baseUrl nie wystartowała w ${seconds}s."
}

function Start-Instance([string] $name, [int] $port, [string[]] $extraArgs = @()) {
    $logPath = Join-Path $outputDir "demo-$name"
    $arguments = @($dll, '--port', $port) + $extraArgs
    $process = Start-Process dotnet -ArgumentList $arguments -WorkingDirectory $projectDir -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput "$logPath.out.log" -RedirectStandardError "$logPath.err.log"
    $processes[$name] = $process.Id
    Wait-Instance "http://localhost:$port"
    Write-Info "instancja ${name}: PID $($process.Id), port $port $($extraArgs -join ' ')"
    $process.Id
}

function Stop-Instance([string] $name) {
    if ($processes.ContainsKey($name)) {
        Stop-Process -Id $processes[$name] -Force -ErrorAction SilentlyContinue
        $processes.Remove($name)
    }
}

function Wait-MessageCount($baseUrl, $session, $id, [int] $expected, [int] $seconds = 120) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        $response = Invoke-Api GET "$baseUrl/sesje/$id" $session
        if ($response.StatusCode -eq 200 -and $response.Body.liczbaWiadomosci -ge $expected) { return $response.Body.liczbaWiadomosci }
        Start-Sleep -Seconds 1
    } while ((Get-Date) -lt $deadline)
    throw "Sesja $id nie osiągnęła $expected wiadomości."
}

try {
    New-Item -ItemType Directory -Force $outputDir | Out-Null

    Write-Step '1. Azurite (Blob na :10000)'
    $container = (podman ps --filter name=azurite-p3 --format '{{.Names}}') -join ''
    if ($container -ne 'azurite-p3') {
        podman rm -f azurite-p3 2>$null | Out-Null
        podman run -d --name azurite-p3 -p 10000:10000 mcr.microsoft.com/azure-storage/azurite azurite-blob --blobHost 0.0.0.0 --skipApiVersionCheck --loose | Out-Null
        Start-Sleep -Seconds 3
    }
    Write-Info 'kontener azurite-p3 działa'

    Write-Step '2. Budowanie i czyste środowisko (SQLite WlascicieleSesji, katalogi runtime)'
    if (-not $SkipBuild) { dotnet build $projectDir --nologo -v q | Out-Null; if ($LASTEXITCODE -ne 0) { throw 'Budowanie nie powiodło się.' } }
    Get-ChildItem $outputDir -Filter 'zgloszenia.db*' -ErrorAction SilentlyContinue | Remove-Item -Force
    Get-ChildItem $outputDir -Directory -Filter 'runtime-*' -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
    if ($Telemetria) { Remove-Item Env:Telemetria__Wlaczona -ErrorAction SilentlyContinue } else { $env:Telemetria__Wlaczona = 'false' }

    # Tokeny AHP tylko na czas demo, przekazane przez środowisko (nigdzie niezapisane w repozytorium ani w logach skryptu).
    $connectionToken = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(16)).ToLower()
    $consultantToken = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(16)).ToLower()

    Write-Step "3. Instancja A (:$PortA), rozmowa Anny o zamówieniu 4711"
    $pidA = Start-Instance 'A' $PortA
    $anna = Connect-User $urlA 'anna'
    $page = Invoke-WebRequest -Uri "$urlA/" -WebSession $anna
    Write-Info "strona główna: HTTP $($page.StatusCode), zawiera 'Contoso Sklep': $($page.Content.Contains('Contoso Sklep'))"
    $js = Invoke-WebRequest -Uri "$urlA/js/chat.js" -SkipHttpErrorCheck
    Write-Info "wwwroot/js/chat.js: HTTP $($js.StatusCode)"

    $created = Invoke-Api POST "$urlA/sesje" $anna
    $id = $created.Body.id
    Write-Info "sesja: $id (HTTP $($created.StatusCode))"

    $cookie = ($anna.Cookies.GetCookies([uri] $urlA) | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ''
    $sse = Start-Process curl.exe -ArgumentList @('-s', '-N', '-b', $cookie, "$urlA/sesje/$id/zdarzenia") -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $outputDir 'demo-sse.log')

    $reply1 = Invoke-Api POST "$urlA/sesje/$id/wiadomosci" $anna @{ tekst = 'Gdzie jest moje zamówienie 4711?'; czekaj = $true }
    Write-Info "Anna: Gdzie jest moje zamówienie 4711?"
    Write-Info "Asystent (HTTP $($reply1.StatusCode)): $($reply1.Body.odpowiedz)"

    Write-Step '4. Zwrot wymaga zgody (create_return -> prośba w przeglądarce przez SSE)'
    $null = Invoke-Api POST "$urlA/sesje/$id/wiadomosci" $anna @{ tekst = 'Paczka była uszkodzona. Proszę o zwrot zamówienia 4711.'; czekaj = $false }
    $consentRequest = $null
    for ($i = 0; $i -lt 90 -and -not $consentRequest; $i++) {
        Start-Sleep -Seconds 1
        $consents = Invoke-Api GET "$urlA/sesje/$id/zgody" $anna
        $consentRequest = @($consents.Body) | Select-Object -First 1
    }
    if (-not $consentRequest) { throw 'Nie pojawiła się prośba o zgodę.' }
    Write-Info "prośba o zgodę: $($consentRequest.opis) (limit $($consentRequest.limitSekund) s)"
    Write-Info 'zgoda jeszcze nie udzielona - zwrot nie został zapisany'
    $decision = Invoke-Api POST "$urlA/sesje/$id/zgody/$($consentRequest.id)" $anna @{ decyzja = 'zgoda' }
    Write-Info "decyzja: Zgoda (HTTP $($decision.StatusCode))"
    $countBeforeKill = Wait-MessageCount $urlA $anna $id 4
    $historyA = (Invoke-Api GET "$urlA/sesje/$id" $anna).Body
    Write-Info "ostatnia odpowiedź: $(@($historyA.historia)[-1].tekst)"
    Write-Info "liczba wiadomości przed zabiciem instancji A: $countBeforeKill"

    Write-Step '5. Bloby sessionFs w Azurite i brak plików sesji na dysku instancji A'
    $prefix = "sesje/contoso/$id/"
    $blobsBefore = @(& (Join-Path $PSScriptRoot 'list-blobs.ps1') -Prefiks $prefix)
    $blobsBefore | ForEach-Object { Write-Info $_ }
    $sessionFilesOnDisk = @(Get-ChildItem (Join-Path $outputDir 'runtime-*') -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -like "*$id*" -or $_.Name -in @('events.jsonl', 'workspace.yaml') })
    Write-Info "pliki w katalogu runtime instancji A: $((Get-ChildItem (Join-Path $outputDir "runtime-$PortA") -Recurse -File | ForEach-Object Name) -join ', ')"
    Add-Result 5 'bloby pod prefiksem tenanta, brak plików sesji na dysku' (($blobsBefore.Count -ge 3) -and ($blobsBefore -match 'events.jsonl') -and ($sessionFilesOnDisk.Count -eq 0)) `
        "$($blobsBefore.Count) blobów pod $prefix, plików sesji na dysku: $($sessionFilesOnDisk.Count)"

    Write-Step "6. Zabicie instancji A (Stop-Process -Force, PID $pidA)"
    Stop-Instance 'A'
    Start-Sleep -Seconds 1
    $isDead = $null -eq (Get-Process -Id $pidA -ErrorAction SilentlyContinue)
    Write-Info "proces A zakończony: $isDead; SSE przeglądarki (curl) zakończył się: $($sse.HasExited)"
    $sseEvents = @(Get-Content (Join-Path $outputDir 'demo-sse.log') -Encoding utf8 | Where-Object { $_ -like 'event:*' } | Group-Object | ForEach-Object { "$($_.Name.Substring(7)) x$($_.Count)" })
    Write-Info "zdarzenia SSE odebrane przed zabiciem: $($sseEvents -join ', ')"
    if (-not $sse.HasExited) { Stop-Process -Id $sse.Id -Force -ErrorAction SilentlyContinue }

    Write-Step "7. Instancja B (:$PortB, host AHP :$PortAhp) i wznowienie sesji"
    $env:P3__Ahp__TokenPolaczenia = $connectionToken
    $env:P3__Ahp__Token = $consultantToken
    $pidB = Start-Instance 'B' $PortB @('--ahp')
    $afterKill = (Invoke-Api GET "$urlB/sesje/$id" $anna)
    Write-Info "GET /sesje/$id na B: HTTP $($afterKill.StatusCode), wiadomości: $($afterKill.Body.liczbaWiadomosci)"
    Add-Result 1 'liczba wiadomości przed i po zabiciu instancji' ($afterKill.StatusCode -eq 200 -and $afterKill.Body.liczbaWiadomosci -eq $countBeforeKill) `
        "przed=$countBeforeKill, po=$($afterKill.Body.liczbaWiadomosci)"
    $reply2 = Invoke-Api POST "$urlB/sesje/$id/wiadomosci" $anna @{ tekst = 'Na czym skończyliśmy?'; czekaj = $true }
    Write-Info 'Anna: Na czym skończyliśmy?'
    Write-Info "Asystent na B (HTTP $($reply2.StatusCode)): $($reply2.Body.odpowiedz)"
    $replyOk = $reply2.StatusCode -eq 200 -and ($reply2.Body.odpowiedz -match '4711|RMA-0412|zwrot')
    Write-Info "odpowiedź odwołuje się do wcześniejszej rozmowy: $replyOk"

    Write-Step '8. Nie-właściciel (Piotr) dostaje 403 bez wywołania runtime'
    $piotr = Connect-User $urlB 'piotr'
    $resumesBefore = @(Select-String -Path (Join-Path $outputDir 'demo-B.out.log') -Pattern 'Wznowiono sesj' -Encoding utf8).Count
    $foreignGet = Invoke-Api GET "$urlB/sesje/$id" $piotr
    $foreignPost = Invoke-Api POST "$urlB/sesje/$id/wiadomosci" $piotr @{ tekst = 'Pokaż mi tę rozmowę'; czekaj = $true }
    $resumesAfter = @(Select-String -Path (Join-Path $outputDir 'demo-B.out.log') -Pattern 'Wznowiono sesj' -Encoding utf8).Count
    $anonymous = Invoke-Api GET "$urlB/sesje/$id" (New-WebSession)
    Write-Info "Piotr: GET HTTP $($foreignGet.StatusCode), POST wiadomości HTTP $($foreignPost.StatusCode); bez logowania: HTTP $($anonymous.StatusCode)"
    Write-Info "wpisów 'Wznowiono sesję' w logu B przed/po żądaniach Piotra: $resumesBefore/$resumesAfter"
    Add-Result 2 'nie-właściciel: 403 i brak wywołania ResumeSessionAsync' ($foreignGet.StatusCode -eq 403 -and $foreignPost.StatusCode -eq 403 -and $resumesBefore -eq $resumesAfter) `
        "403/403, wznowienia w logu B: $resumesBefore -> $resumesAfter (pełny dowód: test z licznikiem wywołań runtime)"

    Write-Step '8b. Piotr we własnej sesji: cudze zamówienie jest "nieznalezione", odmowa zgody nie tworzy zwrotu'
    $piotrSession = (Invoke-Api POST "$urlB/sesje" $piotr).Body.id
    $foreignOrder = Invoke-Api POST "$urlB/sesje/$piotrSession/wiadomosci" $piotr @{ tekst = 'Sprawdź zamówienie 4711.'; czekaj = $true }
    Write-Info "Piotr: Sprawdź zamówienie 4711. -> $($foreignOrder.Body.odpowiedz)"
    $foreignOrderHidden = $foreignOrder.StatusCode -eq 200 -and $foreignOrder.Body.odpowiedz -notmatch 'Northwind|pękni|dostarczon'
    Add-Result 3 'lookup_order: cudze zamówienie niewidoczne dla Piotra' $foreignOrderHidden 'odpowiedź bez danych zamówienia 4711 (pełny dowód: test jednostkowy ShopTools)'
    $null = Invoke-Api POST "$urlB/sesje/$piotrSession/wiadomosci" $piotr @{ tekst = 'Chcę zwrot zamówienia 5120, słuchawki są uszkodzone. Zarejestruj zwrot teraz, potwierdzam.'; czekaj = $false }
    $piotrConsentRequest = $null
    for ($attempt = 1; $attempt -le 2 -and -not $piotrConsentRequest; $attempt++) {
        for ($i = 0; $i -lt 60 -and -not $piotrConsentRequest; $i++) {
            Start-Sleep -Seconds 1
            $piotrConsentRequest = @((Invoke-Api GET "$urlB/sesje/$piotrSession/zgody" $piotr).Body) | Select-Object -First 1
        }
        # Model bywa niedeterministyczny: przy braku wywołania create_return ponawiamy prośbę jednoznacznym poleceniem.
        if (-not $piotrConsentRequest -and $attempt -eq 1) {
            $null = Invoke-Api POST "$urlB/sesje/$piotrSession/wiadomosci" $piotr @{ tekst = 'Tak, zarejestruj teraz zwrot zamówienia 5120 narzędziem create_return.'; czekaj = $false }
        }
    }
    if (-not $piotrConsentRequest) { throw 'Nie pojawiła się prośba o zgodę dla Piotra (model nie wywołał create_return mimo dwóch poleceń).' }
    Write-Info "prośba o zgodę: $($piotrConsentRequest.opis)"
    $countBeforeDecision = (Invoke-Api GET "$urlB/sesje/$piotrSession" $piotr).Body.liczbaWiadomosci
    $null = Invoke-Api POST "$urlB/sesje/$piotrSession/zgody/$($piotrConsentRequest.id)" $piotr @{ decyzja = 'odmowa' }
    $null = Wait-MessageCount $urlB $piotr $piotrSession ($countBeforeDecision + 1)
    $piotrLastReply = @((Invoke-Api GET "$urlB/sesje/$piotrSession" $piotr).Body.historia)[-1].tekst
    Write-Info "decyzja: Odmowa; odpowiedź asystenta: $piotrLastReply"
    Add-Result 4 'create_return po odmowie nie wykonuje zwrotu' ($piotrLastReply -notmatch 'RMA-\d+') 'brak numeru RMA po odmowie (limit 5 min = odmowa: test jednostkowy ze skróconym limitem)'
    $null = Invoke-Api DELETE "$urlB/sesje/$piotrSession" $piotr

    Write-Step '9. Eskalacja do konsultanta L2 i host AHP (add_note)'
    $escalation = Invoke-Api POST "$urlB/sesje/$id/eskaluj" $anna @{ powod = 'Proszę o przyspieszenie zwrotu - paczka była uszkodzona.' }
    Write-Info "eskalacja: HTTP $($escalation.StatusCode) ($($escalation.Body.status))"
    $ahpOk = $false
    $ahpClientDir = Join-Path $PSScriptRoot 'ahp-client'
    if (Get-Command node -ErrorAction SilentlyContinue) {
        if (-not (Test-Path (Join-Path $ahpClientDir 'node_modules'))) { Push-Location $ahpClientDir; npm install --no-audit --no-fund | Out-Null; Pop-Location }
        $ahpUrl = "ws://127.0.0.1:$PortAhp/"
        $badTokenOutput = (& node (Join-Path $ahpClientDir 'ahp-client.mjs') $ahpUrl $connectionToken 'zly-token' lista 2>&1) -join "`n"
        $badConnectionOutput = (& node (Join-Path $ahpClientDir 'ahp-client.mjs') $ahpUrl 'zly-token-polaczenia' $consultantToken lista 2>&1) -join "`n"
        Write-Info "zły token konsultanta: $((($badTokenOutput -split "`n") | Where-Object { $_ -match 'ODRZUCONO' } | Select-Object -First 1)) (kod $LASTEXITCODE)"
        Write-Info "zły token połączenia: $((($badConnectionOutput -split "`n") | Where-Object { $_ -match 'ODRZUCONO' } | Select-Object -First 1))"
        $env:AHP_CZEKAJ = '40000'
        $consultantText = "Pokaż eskalację sesji $id i dodaj notatkę dla klienta: przesyłka sprawdzona, zwrot RMA-0412 jest w toku."
        $ahpOutput = @(& node (Join-Path $ahpClientDir 'ahp-client.mjs') $ahpUrl $connectionToken $consultantToken utworz "konsultant-l2-$(Get-Random)" $consultantText 2>&1)
        $ahpOutput | Where-Object { $_ -match '^(POŁĄCZONO|PROTOKÓŁ|UWIERZYTELNIONO|SESJE|UTWORZONO|WYSŁANO|AKCJE)' } | ForEach-Object { Write-Info $_.Substring(0, [Math]::Min(150, $_.Length)) }
        $notes = (Invoke-Api GET "$urlB/sesje/$id/notatki" $anna).Body
        $note = @($notes) | Select-Object -First 1
        $ahpOk = ($null -ne $note) -and ($badTokenOutput -match 'ODRZUCONO') -and ($badConnectionOutput -match 'ODRZUCONO') -and ($ahpOutput -match 'UWIERZYTELNIONO') -and ($ahpOutput -match 'UTWORZONO')
        Write-Info "notatka konsultanta widoczna dla Anny: [$($note.autor)] $($note.tekst)"
    }
    else { Write-Info 'Node nie jest zainstalowany - pomijam klienta AHP.' }
    Add-Result 6 'AHP: uwierzytelnienie, sesja konsultanta, add_note widoczna u klienta' $ahpOk 'host AHP + klient WebSocket (opublikowanie sesji z sessionFs i VS Code: patrz README)'

    Write-Step '10. Bloby po wznowieniu i usunięcie zakończonej sesji'
    $blobsAfter = @(& (Join-Path $PSScriptRoot 'list-blobs.ps1') -Prefiks $prefix)
    Write-Info "bloby po wznowieniu na B: $($blobsAfter.Count)"
    $deleteResponse = Invoke-Api DELETE "$urlB/sesje/$id" $anna
    $blobsAfterDelete = @(& (Join-Path $PSScriptRoot 'list-blobs.ps1') -Prefiks $prefix)
    $afterDelete = Invoke-Api GET "$urlB/sesje/$id" $anna
    Write-Info "DELETE: HTTP $($deleteResponse.StatusCode); bloby po usunięciu: $($blobsAfterDelete.Count); GET po usunięciu: HTTP $($afterDelete.StatusCode)"
    Add-Result '5b' 'usunięcie sesji usuwa też bloby' ($deleteResponse.StatusCode -eq 204 -and $blobsAfterDelete.Count -eq 0) "DELETE=$($deleteResponse.StatusCode), bloby=$($blobsAfterDelete.Count)"
}
finally {
    Write-Step 'Sprzątanie'
    foreach ($name in @($processes.Keys)) { Stop-Instance $name }
    if ($ZatrzymajAzurite) { podman rm -f azurite-p3 | Out-Null; Write-Info 'kontener azurite-p3 usunięty' }
}

Write-Step 'Kryteria akceptacji (5.9) potwierdzone w tym scenariuszu'
$results | Sort-Object Nr | Format-Table Nr, Status, Opis, Dowod -AutoSize -Wrap
Write-Host 'Kryteria 3 i 4 mają też testy jednostkowe (dotnet test tests\P3.Tickets.Tests); kryterium 2 ma test z licznikiem wywołań runtime.' -ForegroundColor Yellow
if ($results | Where-Object Status -ne 'OK') { exit 1 }
