# Przykład 3: „Sesja, która przeżywa proces” — obsługa zgłoszeń sklepu Contoso

Aplikacja ASP.NET Core (Razor Pages + SSE), która pokazuje, że **sesja Copilot SDK nie jest związana z procesem**:
dwie instancje tej samej aplikacji (`:5001` i `:5002`) współdzielą stan, więc po „zabiciu” jednej rozmowa klienta
toczy się dalej na drugiej — z pełną historią, z tymi samymi narzędziami i z kontrolą właściciela sesji.

| Element | Technologia |
|---|---|
| Interfejs klienta | Razor Pages + `fetch`/`EventSource` (SSE): delty odpowiedzi, wywołania narzędzi, prośby o zgodę |
| Runtime | po jednym `CopilotClient` na instancję (tryb Empty, runtime w procesie, `ForInProcess(…, sessionIdleTimeoutSeconds)`) |
| Stan sesji (`sessionFs`) | Azurite Blob, prefiks `sesje/{tenant}/{sessionId}/`, provider tworzony per tenant |
| Właściciele sesji, zwroty, eskalacje, notatki | współdzielony plik SQLite (`out/p3/zgloszenia.db`) |
| Host AHP (eksperymentalny) | `client.StartAhpHostAsync` na `ws://localhost:7400` z własnym uwierzytelnieniem tokenem |

## Mapa agentów i kodu

| Agent | Rejestracja / utworzenie | Narzędzia | Definicja harnessu |
|---|---|---|---|
| Agent obsługi klienta | [`CopilotSessionRuntime.cs` — utworzenie i wznowienie sesji](./Sessions/CopilotSessionRuntime.cs#L30-L35), [`wznowienie`](./Sessions/CopilotSessionRuntime.cs#L121-L129) | [`ShopTools.cs` — `lookup_order`, `kb_search`, `create_return`](./Tools/ShopTools.cs#L25-L70) | [`CopilotSessionRuntime.cs` — prompt, narzędzia, zgody, streaming i `sessionFs`](./Sessions/CopilotSessionRuntime.cs#L133-L165) |
| Agent konsultanta L2 przez AHP | [`AhpServer.cs` — host AHP oraz callbacki tworzenia i wznowienia sesji](./Ahp/AhpServer.cs#L38-L55) | [`ConsultantTools.cs` — eskalacje i `add_note`](./Tools/ConsultantTools.cs#L14-L45) | [`AhpSessionConfiguration.cs` — prompt, definicje narzędzi, allow-lista i polityka zgód](./Ahp/AhpSessionConfiguration.cs#L17-L38) |

## Architektura

```mermaid
flowchart LR
    subgraph Przegladarka["Przeglądarka klienta (cookie userId)"]
        JS["chat.js<br/>failover :5001 → :5002"]
    end
    subgraph A["Instancja A :5001"]
        RA["CopilotClient<br/>(runtime w procesie)"]
    end
    subgraph B["Instancja B :5002 (--ahp)"]
        RB["CopilotClient<br/>(runtime w procesie)"]
        AHP["Host AHP :7400<br/>+ osobny klient dla L2"]
    end
    Azurite[("Azurite Blob :10000<br/>sesje/{tenant}/{sessionId}/…")]
    SQL[("SQLite<br/>WlascicieleSesji, Zwroty,<br/>Eskalacje, Notatki")]
    L2["Konsultant L2<br/>(klient AHP, token)"]

    JS -- "HTTP + SSE" --> A
    JS -. "po awarii A" .-> B
    RA -- "sessionFs" --> Azurite
    RB -- "sessionFs" --> Azurite
    A --- SQL
    B --- SQL
    L2 -- "WebSocket + token" --> AHP
    AHP -- "add_note, eskalacje" --> SQL
```

### Wznowienie po awarii instancji

```mermaid
sequenceDiagram
    autonumber
    participant K as Klient (Anna)
    participant A as Instancja A :5001
    participant Z as Azurite + SQLite
    participant B as Instancja B :5002

    K->>A: POST /sesje, wiadomości (lookup_order, create_return)
    A->>Z: stan sesji → bloby sesje/contoso/{id}/state/…, właściciel → SQLite
    Note over A: Stop-Process -Force (kill -9)
    K->>B: GET /sesje/{id} (cookie userId=anna)
    B->>Z: czy anna jest właścicielem? (SQLite)
    alt nie-właściciel (Piotr)
        B-->>K: 403 — runtime nie jest wywoływany
    else właściciel
        B->>Z: ResumeSessionAsync(id, narzędzia, OnRequest, provider sessionFs)
        Z-->>B: historia z blobów
        B-->>K: 200, liczba wiadomości = jak przed awarią
    end
    K->>B: „Na czym skończyliśmy?” → odpowiedź z kontekstem
```

## Wymagania

- .NET 10 SDK, Node 22+ (tylko klient AHP w `scripts/ahp-client`), PowerShell 7.
- Zalogowany Copilot (prawdziwy model; tryb Empty, model `auto`) — uwierzytelnienie z `gh auth`/logowania Copilot CLI.
- Podman albo Docker (Azurite). Dane są wyłącznie syntetyczne (`dane/zgloszenia/*.json`; klienci Anna Testowa i Piotr Próbny, e-maile `@example.com`).

## Uruchomienie

### 1. Azurite (Blob na `:10000`)

```powershell
# Docker / podman z providerem compose:
docker compose -f infra/p3.compose.yml up -d

# Równoważnie, gdy provider compose nie jest zainstalowany (podman bez `podman compose`):
podman run -d --name azurite-p3 -p 10000:10000 mcr.microsoft.com/azure-storage/azurite azurite-blob --blobHost 0.0.0.0 --skipApiVersionCheck --loose
```

Domyślny connection string to `UseDevelopmentStorage=true` (publiczny, deweloperski klucz Azurite — tylko lokalnie).

### 2. Dwie instancje

```powershell
dotnet build src\P3.Tickets

# Instancja A (port 5001), katalog roboczy = katalog projektu (wwwroot)
cd src\P3.Tickets
dotnet bin\Debug\net10.0\P3.Tickets.dll --port 5001

# Instancja B (port 5002) z hostem AHP na ws://localhost:7400
dotnet bin\Debug\net10.0\P3.Tickets.dll --port 5002 --ahp
```

Instancja z `--ahp` przy braku tokenów losuje je i wypisuje **raz na stderr procesu** (nie przez `ILogger`; tylko do użytku lokalnego). Własne wartości:
zmienne `P3__Ahp__Token` (token konsultanta L2) i `P3__Ahp__TokenPolaczenia` (`?tkn=` połączenia WebSocket)
albo `appsettings.Local.json` (ignorowany przez git). W repozytorium nie ma żadnego sekretu.

Strona: <http://localhost:5001/zaloguj?u=anna> (logowanie demonstracyjne: cookie `userId`), potem <http://localhost:5001/>.
Klient JS przy awarii adresu automatycznie przechodzi na kolejny z `P3:Instancje`.

### 3. Pełny scenariusz jednym poleceniem

```powershell
.\scripts\demo-p3.ps1                  # Azurite → A → rozmowa → kill → B → wznowienie → 403 → AHP → usunięcie
.\scripts\demo-p3.ps1 -ZatrzymajAzurite  # na końcu usuwa też kontener azurite-p3
.\scripts\list-blobs.ps1 -Prefiks sesje/contoso/   # bloby sessionFs w Azurite (REST List Blobs)
```

Skrypt kończy się kodem `1`, jeśli którekolwiek kryterium akceptacji nie jest spełnione. Zapis przebiegu: `.\scripts\demo-p3.ps1 *> out\p3\demo.txt` (`out/` jest ignorowany przez git).

### Rozwiązywanie problemów z AHP i SQLite

- `AHP session catalog is already in use` oznacza, że inny proces nadal używa katalogu `out\p3\runtime-<port>\ahp`; zatrzymaj proces wskazany w komunikacie i uruchom tylko jedną instancję AHP na danym porcie.
- `bind 127.0.0.1:7400` oznacza zajęty port AHP; sprawdź `Get-NetTCPConnection -LocalPort 7400` i zakończ poprzednią instancję.
- `no such table: Notatki` przy równoległym starcie instancji oznaczało wyścig inicjalizacji wspólnej bazy. Schemat jest teraz tworzony atomowo; nie usuwaj tabeli ręcznie. Przy celowo czystym demo skrypt usuwa plik `out\p3\zgloszenia.db` przed startem.

## Konfiguracja (`P3`)

| Klucz | Domyślnie | Znaczenie |
|---|---|---|
| `P3:Tenant` | `contoso` | tenant w prefiksie blobów i ID sesji (`{tenant}-{userId}-{guid}`) |
| `P3:Blob:ConnectionString` / `Kontener` | `UseDevelopmentStorage=true` / `zgloszenia` | magazyn `sessionFs` |
| `P3:Zgoda:LimitSekund` | `300` | po tylu sekundach bez decyzji prośba o zgodę = odmowa |
| `P3:IdleSekundy` | `1800` | `sessionIdleTimeoutSeconds` runtime — po 30 min bezczynności sesja jest zwalniana z pamięci, stan zostaje w blobach |
| `P3:SciezkaSqlite` | `out/p3/zgloszenia.db` | wspólny plik SQLite instancji |
| `P3:Instancje` | `5001`, `5002` | adresy do failoveru w przeglądarce |
| `P3:Ahp:Wlaczony` / `Port` / `Token` / `TokenPolaczenia` / `WaznoscMinut` | `false` / `7400` / losowe / losowe / `480` | host AHP (włączany też przełącznikiem `--ahp`) |

## Narzędzia i uprawnienia

| Narzędzie | Kto | Zgoda | Uwagi |
|---|---|---|---|
| `lookup_order` | klient | nie (`skip_permission`) | `userId` z domknięcia sesji, nie z argumentów modelu; cudze zamówienie = „nie znaleziono” |
| `kb_search` | klient | nie (`skip_permission`) | do 3 artykułów z bazy wiedzy (10 artykułów) |
| `create_return` | klient | **tak** | `Permissions.OnRequest` → prośba w przeglądarce przez SSE (Zgoda/Odmowa); brak decyzji w 5 min = odmowa; idempotentne (ponowny zwrot → `juz_zgloszony`) |
| `add_note` | tylko klient AHP konsultanta | nie | zapis do SQLite `Notatki` (tylko dla sesji z otwartą eskalacją); klient widzi je w `GET /sesje/{id}/notatki` |

`OnRequest` domyślnie **odmawia** wszystkiego, czego nie dopuszcza jawnie (`PermissionPolicy`); `ApproveAll` nie jest używane.
Prompty systemowe są w plikach `prompts/obsluga-klienta.md` i `prompts/konsultant-l2.md`.
Tekst wpisany przez klienta w eskalacji (powód, streszczenie) nie trafia do promptu systemowego konsultanta, tylko do wyniku narzędzia
`pokaz_eskalacje` jako dane niezaufane. `add_note` nie pyta o zgodę, więc zakres jest ograniczony: tylko klient AHP z tożsamością
konsultanta i tylko sesje z eskalacją (świadomie przyjęte ryzyko przykładu demonstracyjnego).

### Endpointy

| Metoda | Ścieżka | Opis |
|---|---|---|
| `GET` | `/zaloguj?u=anna` | logowanie demonstracyjne (cookie `userId`, HttpOnly, 8 h) |
| `POST` | `/sesje` | nowa sesja; zapis właściciela w SQLite |
| `GET` | `/sesje/{id}` | stan sesji (właściciel; wznawia sesję na bieżącej instancji) — nie-właściciel: **403** |
| `POST` | `/sesje/{id}/wiadomosci` | tura; `czekaj:true` zwraca odpowiedź, inaczej wyniki płyną przez SSE |
| `GET` | `/sesje/{id}/zdarzenia` | strumień SSE: `delta`, `narzedzie`, `zgoda`, `tura`, `wiadomosc`, `bezczynnosc`, `eskalacja`, `notatka` (notatki mają `id:`, więc po ponownym połączeniu przeglądarka wysyła `Last-Event-ID`) |
| `GET`/`POST` | `/sesje/{id}/zgody[/{consentId}]` | oczekujące prośby o zgodę i decyzja klienta |
| `POST` | `/sesje/{id}/eskaluj` | eskalacja do L2 (zapis w SQLite + streszczenie ostatnich wiadomości) |
| `GET` | `/sesje/{id}/notatki` | notatki konsultanta |
| `DELETE` | `/sesje/{id}` | `DeleteSessionAsync` po sprawdzeniu właściciela + usunięcie blobów |

> Uwierzytelnienie cookie jest **demonstracyjne** (cookie współdzielone między portami `localhost`, dzięki czemu klient po failoverze
> jest rozpoznany). W produkcji: Entra ID/OIDC i podpisane tokeny, nie czytelne `userId`.

## `sessionFs` w Azurite — jak to działa

- `CopilotClientOptions.SessionFs` (konwencje POSIX, `InitialWorkingDirectory=/work`, `SessionStatePath=/state`) + `ResolveSessionFsProvider`
  zwraca provider **per tenant**; `CreateSessionOptions.State.CreateSessionFsProvider` i `ResumeSessionOptions` dostają ten sam provider
  (po wznowieniu trzeba go podać ponownie, podobnie jak narzędzia i `OnRequest`).
- Pliki sesji (`events.jsonl`, `workspace.yaml`, `checkpoints/index.md`) lądują jako bloby `sesje/{tenant}/{sessionId}/state/…`;
  katalogi to puste bloby `.katalog`; `events.jsonl` jest append blobem.
- Na dysku instancji zostają tylko `config.json` i pliki blokad runtime (`out/p3/runtime-{port}`) — bez plików sesji.
- **Po usunięciu sesji** runtime potrafi jeszcze dopisać `events.jsonl`. Dlatego provider po oznaczeniu sesji jako usuniętej ignoruje
  zapisy. Znacznik jest wspólny dla instancji (tabela SQLite `SesjeUsuniete`, odczyt co najwyżej co 2 s), a nieudane usuwanie go cofa
  (test integracyjny `…late_runtime_writes_do_not_resurrect_blobs`). `DELETE` usuwa też eskalację i notatki sesji.
- Zwolnienie sesji po bezczynności (`IdleSekundy`) jest przezroczyste: następna operacja dostaje „Session not found”, aplikacja wznawia
  sesję z blobów i ponawia operację raz.

## Host AHP (eksperymentalny)

Instancja z `--ahp` wywołuje `client.StartAhpHostAsync(new AhpHostOptions { Authentication = new AhpHostAuthentication.Custom(…), LocalServer = new() { Port = 7400, Token = … } })`.
Uwierzytelnienie sprawdza token konsultanta L2 (`P3__Ahp__Token`); połączenie WebSocket wymaga dodatkowo tokenu `?tkn=`.
Callbacki tworzenia i wznawiania sesji dokładają prompt `konsultant-l2.md`, narzędzia (w tym `add_note`) i `OnRequest`.

Klient referencyjny (bez VS Code):

```powershell
cd scripts\ahp-client; npm install
node ahp-client.mjs ws://localhost:7400 <TokenPolaczenia> <TokenAhp> lista
node ahp-client.mjs ws://localhost:7400 <TokenPolaczenia> <TokenAhp> utworz konsultant-l2-001 "Pomóż klientowi z zamówienia 4711 i dodaj notatkę."
```

### Ograniczenia i odchylenia od założeń (zweryfikowane w praktyce na SDK 2.0.10)

- **`sessionFs` nie działa razem z AHP**: `PublishSessionAsync` zawodzi dla sesji z `sessionFs`, a dołączenie do opublikowanej sesji lokalnej
  kończy się „application session materialization failed”. Dlatego instancja `--ahp` ma **osobny `CopilotClient` bez `sessionFs`** dla sesji
  konsultanta (jego stan jest na dysku: `out/p3/runtime-5002/ahp`), a sesja klienta pozostaje w Azurite.
- **Eskalacja nie przekazuje „tej samej” sesji** — klient zapisuje eskalację (z streszczeniem 8 ostatnich wiadomości) w SQLite,
  konsultant tworzy sesję L2 przez AHP, a `add_note` zapisuje notatkę do SQLite; strumień SSE klienta odpytuje notatki co ok. 1 s
  (działa między instancjami).
- Host AHP **nie pozwala zmienić `EnableConfigDiscovery`** w konfiguracji sesji („must preserve host setting”) — aplikacja zostawia ustawienie hosta.
- Zweryfikowano: start hosta, uwierzytelnienie (poprawny token → sesja; zły token konsultanta → „application authentication was rejected”;
  zły token połączenia → odrzucone połączenie WebSocket), utworzenie sesji L2, wywołanie `add_note` przez model i widoczność notatki u klienta.
- **Niezweryfikowane**: VS Code „Add Remote Agent Host” (wymaga GUI VS Code) oraz dołączenie Copilot CLI do hosta — zainstalowane CLI 1.0.127
  nie ma przełącznika `--ahp` (jest tylko `--connect`).

## Testy

```powershell
dotnet test tests\P3.Tickets.Tests                          # 98 testów jednostkowych (bez Azurite i modelu)
dotnet test tests\P3.Tickets.Tests --filter Category=Integracja   # 10 testów na Azurite (kontener azurite-p3 musi działać)
```

Pokryte m.in.: `lookup_order` (cudze zamówienie, brak zamówienia), prośby o zgodę (zgoda, odmowa, **brak decyzji = odmowa** z limitem skróconym w teście),
403 dla nie-właściciela **z licznikiem wywołań runtime**, parser argumentów instancji, ID sesji, SQLite (właściciele, zwroty, eskalacje, notatki),
uwierzytelnienie AHP, provider `sessionFs` w Blob (odczyt/zapis/append/rename/readdir/rm, izolacja tenantów, tombstone po usunięciu).

## Kryteria akceptacji (5.9)

| # | Kryterium | Status | Dowód |
|---|---|---|---|
| 1 | Liczba wiadomości przed i po `kill -9` instancji A jest równa | spełnione | demo: przed = po (w przebiegach 4 = 4 i 6 = 6); odpowiedź B odwołuje się do wcześniejszej rozmowy (RMA-0412) |
| 2 | Brak `ResumeSessionAsync` dla nie-właściciela | spełnione | test jednostkowy z licznikiem (`SessionEndpointsTests`) + demo: Piotr dostaje 403, a log instancji B nie rejestruje kolejnego „Wznowiono sesję” |
| 3 | Test jednostkowy `lookup_order` | spełnione | `ShopToolsTests` + demo: Piotr pytający o zamówienie Anny dostaje „nie znaleziono” |
| 4 | `create_return` bez zgody się nie wykonuje; brak decyzji = odmowa | spełnione | `ConsentBrokerTests` (limit skrócony) + demo: przed zgodą zwrot nie istnieje, po „Zgoda” powstaje RMA, odmowa Piotra |
| 5 | Bloby pod prefiksem tenanta, brak plików sesji na dysku instancji | spełnione | demo: 7 blobów pod `sesje/contoso/{id}/`, na dysku tylko `config.json` i blokady; po `DELETE` 0 blobów |
| 6 | Host AHP | spełnione częściowo | start hosta, uwierzytelnienie tokenem, lista/utworzenie sesji L2 klientem WebSocket, `add_note` → notatka u klienta; **nie zweryfikowano** VS Code ani Copilot CLI (patrz ograniczenia) |

Dodatkowo zweryfikowano zwalnianie sesji po bezczynności (`P3__IdleSekundy=10`): po 45 s kolejna wiadomość działa i pamięta kontekst
(sesja wznowiona z blobów, historia zachowana).

### Nie zweryfikowano

- Zabicie instancji **w trakcie tury** (odzyskiwanie przerwanej tury) — scenariusz zabija instancję po zakończonej turze.
- Telemetria OTLP w trybie włączonym (demo uruchamiane z `Telemetria__Wlaczona=false`, chyba że podano `-Telemetria`).
- Prawdziwe 30 minut bezczynności (sprawdzono skróconą wartość konfiguracji).
