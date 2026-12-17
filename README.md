# Azure Club 17.12.2026 — przykłady: Microsoft Copilot SDK 2.0 i Microsoft Agent Framework

```text
       *
      /\
     /  \
    /____\
    /    \
   /______\
   /      \
  /________\
      ||
      ||
```

Azure Club 17 Grudnia 2026

przykład startowy 00, pięć przykładów w C# (.NET 10) i jeden dodatkowy w Rust.
Na początek: [przykład 00](src/P0.Start/README.md) — tryby `Empty` i `CodingAgent`, runtime w procesie, w procesie potomnym i na wspólnym serwerze.
Wszystkie uruchamiają się **lokalnie**, a model pochodzi z katalogu Copilot — przykłady używają **aktualnie zalogowanego konta GitHub** i w projekcie 00 - OpenRouter.
(GitHub CLI: `gh auth status`), bez kluczy API i bez tokenów w repozytorium.

> Wspólny wzorzec przykładów biznesowych: **dane → agent proponuje → kod sprawdza → człowiek decyduje.**

## Przykłady

| #    | Projekt                                             | Wzorzec                                 | Najważniejsze mechanizmy                                     | README                                   |
| ---- | --------------------------------------------------- | --------------------------------------- | ------------------------------------------------------------ | ---------------------------------------- |
| 0    | `src/P0.Start`                                      | pierwsze kroki                          | tryby `Empty` i `CodingAgent`, runtime w procesie (`ForInProcess`), w procesie potomnym (`ForSpawnedStdio`) i na wspólnym serwerze (`ForSpawnedTcp` + `ForTcp`), zgody tylko na odczyt | [README](src/P0.Start/README.md)         |
| 1    | `src/P1.Credit` (+ `Credit.Agent`, `Credit.Domain`) | koordynator z personami                 | `agents.definitions`, skill z polityką, hooki, zgody, pytanie do analityka, typowany wynik, walidator cytatów | [README](src/P1.Credit/README.md)        |
| 2    | `src/P2.Ksef`                                       | tysiące krótkich sesji                  | tryb `Empty`, allow-lista, `SendAndWaitAsync<T>`, walidator, `Parallel.ForEachAsync`, LargeOutput, `AbortAsync`, OpenTelemetry | [README](src/P2.Ksef/README.md)          |
| 3    | `src/P3.Tickets`                                    | sesja jako trwały zasób                 | `sessionFs` w Blob, `ResumeSessionAsync` w innej instancji, właściciel sesji, zgoda na zapis, host AHP | [README](src/P3.Tickets/README.md)       |
| 4    | `src/P4.Factory`, `src/P4.Worker`                   | koordynator i workerzy                  | narzędzia koordynatora, runtime w kontenerze przez TCP, sesje w chmurze GitHub, sandbox, bramki w kodzie | [README](src/P4.Factory/README.md)       |
| 5    | `src/P5.CreditProcess`                              | proces o znanych krokach                | Workflows, fan-out/fan-in, `RequestPort`, checkpointy, Durable Task, agent z przykładu 1 w executorach | [README](src/P5.CreditProcess/README.md) |
| +    | `rust/guardian`                                     | obrona warstwowa przed wyciekiem danych | `models.requestHandler`, hook po narzędziu, tokenizacja, BYOK do fałszywego endpointu w testach | [README](rust/guardian/README.md)        |

Scenariusze pokazów w sesji: [`docs/pokazy.md`](docs/pokazy.md).

## Stan weryfikacji (15.12.2026, gałąź `main`)

Testy uruchomione na scalonym `main`. Testy z modelem korzystają z konta zalogowanego w `gh`, a model `auto` wybiera runtime.

| Przykład              | Testy jednostkowe                                      | Testy z prawdziwym modelem / na żywo                         | Czego nie zweryfikowano                                      |
| --------------------- | ------------------------------------------------------ | ------------------------------------------------------------ | ------------------------------------------------------------ |
| wspólne (`Shared`)    | 19 ✔                                                   | 3 ✔                                                          | —                                                            |
| 0 — pierwsze kroki    | 26 ✔                                                   | 4 ✔ (w procesie, proces potomny, coding-agent, dwóch klientów na wspólnym serwerze) | —                                                            |
| 1 — wniosek kredytowy | 40 (P1) + 33 (`Credit.Domain`) + 80 (`Credit.Agent`) ✔ | 2 + 4 ✔ (DTI 51,4% → 39,5% przy 250 000 zł)                  | —                                                            |
| 2 — KSeF              | 80 ✔                                                   | 5 ✔ (40 faktur: 27 regułą, 12 agentem, 1 EUR; 0 otwartych sesji) | —                                                            |
| 3 — zgłoszenia        | 102 ✔                                                  | 10 ✔ (Azurite), `scripts/demo-p3.ps1`                        | dołączenie VS Code i Copilot CLI do hosta AHP (sprawdzony klient `scripts/ahp-client`), zabicie instancji w trakcie tury, prawdziwe 30 min bezczynności |
| 4 — fabryka poprawek  | 211 ✔                                                  | 3 ✔ (podman, obowiązkowe proxy pakietów)                     | pełny przebieg backendu chmurowego (tworzyłby PR-y), eksport OTLP do Aspire (bez zapytania do dashboardu) |
| 5 — proces kredytowy  | 13 ✔                                                   | 1 ✔; przebieg Durable z zabiciem workera i wznowieniem — ręcznie | automatyczny test kill/restart, podgląd śladu w UI Aspire    |
| Rust — strażnik       | 44 + 7 (fałszywy endpoint) ✔                           | 4 ✔ (`cargo test -- --ignored`)                              | treść żądań WebSocket na drucie (potwierdzona pośrednio)     |

Szczegóły, odstępstwa od specyfikacji i ograniczenia są w README każdego przykładu. Model `auto` zmienia się między
przebiegami, więc treść rekomendacji i liczba poprawek mogą się różnić. Liczby liczy kod, więc są stałe.

## Struktura repozytorium

```text
AzureClub.Examples.slnx        # rozwiązanie (wszystkie projekty .NET)
Directory.Build.props           # net10.0, Nullable, TreatWarningsAsErrors
Directory.Packages.props        # centralne wersje pakietów
src/
  Shared/                      # biblioteka wspólna: fabryka klienta, typowana tura, dziennik zdarzeń, telemetria, dane syntetyczne
  Credit.Domain/                # scoring, polityka, typy (przykłady 1 i 5)
  Credit.Agent/                 # CreditAgent (przykłady 1 i 5)
  P0.Start/                    # przykład 00: pierwsze kroki (tryby klienta, runtime w procesie / potomny / wspólny serwer)
  P1.Credit/  P2.Ksef/  P3.Tickets/  P4.Factory/  P4.Worker/  P5.CreditProcess/
rust/guardian/                  # przykład dodatkowy (Cargo)
dane/                           # dane syntetyczne i ich generator (dane/Generator); zawsze LF (.gitattributes)
skills/                         # SKILL.md: polityka-kredytowa, dekretacja
tests/                          # xUnit: <Projekt>.Tests
infra/                          # compose dla przykładów 3 i 5, sieć i proxy workerów przykładu 4 (infra/p4)
scripts/                        # przykład 3: demo-p3.ps1 (pełny scenariusz), list-blobs.ps1, klient AHP (Node)
docs/pokazy.md                  # scenariusze pokazów
```

## Wymagania

- .NET 10 SDK (testowane na SDK 11 z celem `net10.0`), aktualny Rust stable.
- Konto GitHub z subskrypcją Copilot, zalogowane w GitHub CLI (`gh auth login`) — runtime Copilot używa go automatycznie (`authType: gh-cli`).
- Natywny runtime Copilot jest w pakiecie `Microsoft.Copilot.SDK` — instalacja Copilot CLI nie jest potrzebna.
  Zmienna `COPILOT_CLI_PATH` wskazująca samodzielny `copilot.exe` przesłania wbudowany runtime, dlatego `CopilotFactory` usuwa ją **tylko dla własnego procesu**.
- Podman albo Docker dla usług pomocniczych (Azurite, emulator Durable Task Scheduler, Aspire Dashboard, kontenery workerów).
- Źródła pakietów jak na hoście — proxy pakietów `packagefeedproxy.microsoft.io` (NuGet: `azure-default` w `NuGet.Config`
  użytkownika; npm i cargo analogicznie). **W przykładzie 4 to wymóg**: obraz workera ma tylko to źródło NuGet,
  a `api.nuget.org` jest zablokowane przez proxy workerów (szczegóły: [README przykładu 4](src/P4.Factory/README.md#wymagania)).

## Szybki start

```powershell
dotnet build AzureClub.Examples.slnx
dotnet test AzureClub.Examples.slnx                       # testy jednostkowe (bez modelu)
dotnet test AzureClub.Examples.slnx --filter Category=Integracja   # testy z prawdziwym modelem (konto zalogowane w gh)
dotnet run --project dane/Generator -- --wszystko         # deterministyczne dane syntetyczne (ziarno 20261217)
```

Testy z modelem są domyślnie pomijane (`VSTestTestCaseFilter` w `Directory.Build.props`); filtr z wiersza poleceń zastępuje to ustawienie.

Lokalny podgląd telemetrii (Aspire Dashboard; UI na `http://localhost:18888`, OTLP/gRPC `4317`, OTLP/HTTP `4318`):

```powershell
podman run --rm -d -p 18888:18888 -p 4317:18889 -p 4318:18890 `
  -e DASHBOARD__FRONTEND__AUTHMODE=Unsecured -e DASHBOARD__OTLP__AUTHMODE=Unsecured `
  --name aspire-dashboard mcr.microsoft.com/dotnet/aspire-dashboard:latest
```

## Konfiguracja wspólna

`appsettings.json` każdego projektu (nadpisywane zmiennymi środowiskowymi, np. `Model__Nazwa=gpt-6-sol`):

```json
{
  "Model": { "Nazwa": "auto" },
  "Telemetria": { "OtlpEndpoint": "http://localhost:4317", "NazwaUslugi": "p2-ksef" },
  "Limity": { "TuraSekundy": 60, "MaksRownolegle": 6, "LargeOutputBajty": 2000 }
}
```

