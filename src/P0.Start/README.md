# Przykład 00 — pierwsze kroki z GitHub Copilot SDK

Przykład pokazuje klienta, runtime i sesje Copilot SDK 2.0 oraz dwie niezależne decyzje:

1. **Tryb klienta** (`CopilotClientOptions.Mode`) — jakie ustawienia domyślne dostaje sesja.
2. **Gdzie działa runtime** (`CopilotClientOptions.Runtime`) — w procesie, w procesie potomnym albo na wspólnym serwerze.

Domyślne uruchomienie wykonuje **kolejno lokalne przykłady**: dwie sesje we wspólnym runtime ze wznowieniem,
osobny runtime na sesję ze wznowieniem oraz porównanie trybów `empty` i `coding-agent`. Opcjonalny piąty krok
pokazuje OpenRouter. Zewnętrzny serwer to osobny przykład; nie jest potrzebny do domyślnego startu. SDK jest używane
bezpośrednio, bez `CopilotFactory` z biblioteki `Shared`.

**Domyślnie model używa uwierzytelniania GitHub Copilot** — klucz OpenRouter nie jest potrzebny ani wczytywany.
Własny klucz jest używany tylko po jawnym podaniu `--openrouter` (w skrypcie `-OpenRouter`).

## Mapa agentów i kodu

W tym przykładzie nie ma nazwanych `CustomAgentConfig`: agentem jest domyślny agent każdej sesji, a jego harness tworzą opcje klienta i sesji.

| Agent | Rejestracja / utworzenie | Narzędzia | Definicja harnessu |
|---|---|---|---|
| Agent sesji `Empty` lub `CodingAgent` | [`StartExample.cs` — utworzenie klienta i sesji](./StartExample.cs#L19-L23) | [`SessionSetup.cs` — `podaj_godzine` i allow-lista trybu `Empty`](./SessionSetup.cs#L40-L53); w `CodingAgent` narzędzia są wbudowane w runtime | [`ClientSetup.cs` — tryb i połączenie z runtime](./ClientSetup.cs#L16-L37), [`SessionSetup.cs` — `CreateSessionOptions`](./SessionSetup.cs#L13-L64) |

## Tryby klienta

| Opcja | `Mode` | Co dostaje sesja | Kiedy |
|---|---|---|---|
| `--tryb empty` (domyślnie) | `CopilotClientMode.Empty` | nic domyślnie: brak wbudowanych narzędzi, brak instrukcji/MCP/skilli z dysku (`EnableConfigDiscovery = false`); model widzi tylko narzędzia z jawnej allow-listy — tu jedno własne narzędzie `podaj_godzine` | aplikacje i serwery wielu użytkowników |
| `--tryb coding-agent` | `CopilotClientMode.CodingAgent` | ustawienia jak w Copilot CLI: wbudowane narzędzia (`glob`, `view`, powłoka, zapis plików…) działające na systemie hosta | własny agent kodujący dla jednego użytkownika |

W obu trybach każde żądanie zgody (odczyt, zapis, powłoka, sieć) przechodzi przez `Permissions.OnRequest`.
Przykład zatwierdza wyłącznie odczyt (`ReadOnlyPolicy`), więc `coding-agent` może przeglądać pliki, ale niczego nie zmieni.
SDK ostrzega: **trybu `CodingAgent` nie używaj w aplikacjach serwerowych dla wielu użytkowników** — jego narzędzia mają dostęp do systemu hosta.

## Gdzie działa runtime

```mermaid
flowchart LR
    subgraph A["--runtime w-procesie"]
        A1["P0.Start<br/>CopilotClient"] -->|FFI| A2["runtime<br/>(biblioteka natywna)"]
    end
    subgraph B["--runtime potomny"]
        B1["P0.Start<br/>CopilotClient"] -->|stdin/stdout| B2["copilot-runtime.exe<br/>(proces potomny)"]
    end
    subgraph C["serwer + --runtime serwer"]
        C0["P0.Start serwer<br/>(właściciel)"] -->|uruchamia| C2["copilot-runtime.exe<br/>TCP :4400"]
        C1["klient 1"] -->|TCP + token| C2
        C3["klient 2"] -->|TCP + token| C2
    end
```

| Opcja | `RuntimeConnection` | Co się dzieje |
|---|---|---|
| `--runtime w-procesie` (domyślnie) | `ForInProcess(katalogDanych)` | biblioteka natywna runtime ładuje się do procesu aplikacji; brak procesu potomnego, najszybszy start |
| `--runtime potomny` | `ForSpawnedStdio(path: null, baseDirectory: …)` | SDK uruchamia runtime z pakietu jako proces potomny i rozmawia z nim przez stdin/stdout; awaria runtime nie wywraca aplikacji |
| `serwer` | `ForSpawnedTcp(port, token, …)` | proces-właściciel uruchamia runtime nasłuchujący na TCP i trzyma go przy życiu do Enter/Ctrl+C |
| `--runtime serwer` | `ForTcp(host, port, token)` | klient łączy się z już działającym runtime; nie uruchamia go i nie zatrzymuje — wielu klientów (także w różnych trybach) współdzieli jeden runtime |

Na wspólnym serwerze narzędzia wbudowane (`coding-agent`) działają po stronie runtime, w jego środowisku i z uprawnieniami
procesu `serwer`, a nie klienta.

### Wspólny runtime a osobny runtime na sesję

```mermaid
flowchart LR
    subgraph shared["--demo: jeden runtime"]
        client["Klient"] --> runtime["Wspólny runtime"]
        runtime --> a["Sesja A / historia A"]
        runtime --> b["Sesja B / historia B"]
    end
    subgraph separate["--demo-osobne: runtime na sesję"]
        ca["Klient A"] -->|stdio| ra["Proces runtime A"] --> sa["Sesja A / katalog danych A"]
        cb["Klient B"] -->|stdio| rb["Proces runtime B"] --> sb["Sesja B / katalog danych B"]
    end
```

| | `--demo` | `--demo-osobne` |
|---|---|---|
| Liczba runtime | Jeden dla obu sesji; może być zewnętrznym serwerem TCP | Osobny proces potomny na każdą sesję, bez serwera TCP |
| Stan | Oddzielne historie we wspólnym runtime i katalogu danych | Osobny proces i katalog danych dla A oraz B |
| Wznowienie | Po trzech sekundach w tym samym działającym runtime | Po zatrzymaniu runtime A i trzech sekundach: nowy runtime korzysta z katalogu A |
| Koszt | Jeden start i wspólne zasoby | Dodatkowy start i pamięć na każdy runtime; program wypisuje czas startu runtime i utworzenia sesji |

Oba warianty zapisują w rozmowach różne fikcyjne nazwy i sprawdzają zdarzenia historii. `--demo-osobne` zatrzymuje A,
potem zadaje pytanie B, by pokazać, że B nadal działa, i wznawia A po identyfikatorze z jego katalogu danych.
Opcje narzędzi, zgód i BYOK są przekazywane ponownie przy wznowieniu. Odpowiedzi modelu są niedeterministyczne;
sprawdzenie zdarzeń jest od nich niezależne. `DisposeAsync` nie usuwa zapisanej sesji; `DeleteSessionAsync` usuwa ją trwale.

Oddzielne procesy zmniejszają współdzielenie pamięci i wpływ zatrzymania runtime, ale **nie gwarantują pełnej izolacji**:
oba działają jako ten sam użytkownik i mogą korzystać z tych samych plików hosta, sieci, poświadczeń i zasobów modelu.
Identyfikator sesji nie jest autoryzacją. Dla niezaufanych użytkowników potrzebne są kontrola dostępu oraz odpowiednia
izolacja środowiska; proces na sesję to nie Docker ani sandbox. Ten przykład nie dowodzi izolacji bezpieczeństwa.

## Uruchomienie

Wymagania jak w [głównym README](../../README.md#wymagania): .NET 10 SDK i konto GitHub z Copilot zalogowane w `gh` (dla BYOK zamiast konta wystarczy klucz dostawcy).

W Visual Studio ustaw `P0.Start` jako projekt startowy i wybierz **Start** (F5). Domyślna sekwencja nie wymaga
serwera ani `P0_TOKEN`. Równoważnie w terminalu, z katalogu repozytorium:

```powershell
dotnet run --project src/P0.Start
# Równoważnie: dotnet run --project src/P0.Start -- --wszystkie
```

Domyślne kroki używają GitHub Copilot; aby dodać krok OpenRouter, skonfiguruj klucz i model oraz podaj `--openrouter`
(w Visual Studio: właściwości debugowania projektu → argumenty wiersza polecenia). Sama obecność klucza w `.env`
nie uruchamia BYOK. Sekwencja zatrzymuje się przy pierwszym błędzie; wywołania modelu mogą trwać kilka minut i generować koszty.

### Oddzielny przykład z serwerem

Ten wariant wymaga **dwóch uruchomień programu**. W pierwszym oknie uruchom serwer i pozostaw go włączonego:

```powershell
dotnet run --project src/P0.Start -- serwer --port 4400
# Skopiuj wypisany token; Enter albo Ctrl+C zatrzyma serwer i runtime.
```

W drugim oknie uruchom klienta:

```powershell
$env:P0_TOKEN = '<token wypisany przez serwer>'
dotnet run --project src/P0.Start -- --runtime serwer --demo --port 4400
```

`P0_TOKEN` jest **wyłącznie tokenem połączenia klienta z lokalnym serwerem runtime**, a nie tokenem GitHub ani kluczem
BYOK. W trybie domyślnym uwierzytelnianiem modelu zajmuje się GitHub Copilot; w trybie `--openrouter` używany jest
osobny `OPENROUTER_API_KEY`. Po zakończeniu zatrzymaj serwer w pierwszym oknie.

Pojedynczy przykład można nadal uruchomić bez pełnego pokazu:

```powershell
dotnet run --project src/P0.Start -- --tryb empty                   # jedna wiadomość, runtime w procesie
dotnet run --project src/P0.Start -- --tryb coding-agent            # wbudowane narzędzia, zgody tylko na odczyt
dotnet run --project src/P0.Start -- --runtime potomny              # runtime jako proces potomny
dotnet run --project src/P0.Start -- --tryb coding-agent "Co jest w README.md?"
dotnet run --project src/P0.Start -- --demo                         # dwie sesje i jeden runtime
dotnet run --project src/P0.Start -- --demo-osobne                  # osobny runtime na każdą sesję
dotnet run --project src/P0.Start -- --help
```

`--demo-osobne` zawsze uruchamia własne procesy potomne i nie łączy się z serwerem TCP; nie można go łączyć z `--demo`,
`--runtime` ani opcjami połączenia z serwerem (`--host`, `--port`, `--token`). Katalogi stanu `A` i `B` w `%LOCALAPPDATA%\AzureClub.Examples\copilot\p0-separate\<id>` są wypisywane
na konsolę i pozostają na dysku po zakończeniu — można je usunąć ręcznie, gdy zapisane rozmowy nie będą już potrzebne.

Alternatywnie skrypt PowerShell 7 buduje projekt, uruchamia osobno serwer i klienta z przykładem wspólnego runtime,
a na końcu zatrzymuje serwer. Port musi być wolny:

```powershell
.\src\P0.Start\run-server.ps1
# Opcjonalnie inny tryb i port:
.\src\P0.Start\run-server.ps1 -Tryb coding-agent -Port 4401
```

Do istniejącego serwera można także podłączyć osobne pojedyncze przykłady:

```powershell
$env:P0_TOKEN = '<token wypisany przez serwer>'
dotnet run --project src/P0.Start -- --runtime serwer --port 4400
dotnet run --project src/P0.Start -- --runtime serwer --port 4400 --tryb coding-agent "Wypisz pliki"
```

Przykładowy wynik:

```text
tryb: Empty, runtime: w procesie, dostawca modelu: GitHub Copilot, model: auto
sesja: 5ed08547-0d06-4273-9565-cc2fa779ae90
> Która jest teraz godzina? Użyj narzędzia i odpowiedz jednym zdaniem.
  [narzędzie] podaj_godzine
Obecnie jest 11:56:44 czasu lokalnego (+01:00).
```

Typowe błędy: zły token → „Wspólny serwer odrzucił token…”, brak serwera → „Brak wspólnego serwera na 127.0.0.1:4400…”.
Po twardym zabiciu procesu `serwer` (np. z Menedżera zadań) runtime może zostać — zatrzymuj serwer Enterem albo Ctrl+C.

## Własny model: OpenRouter (BYOK)

Opcja `--openrouter` wybiera dostawcę OpenAI-compatible zamiast domyślnego modelu GitHub Copilot. Utwórz klucz
w [OpenRouter](https://openrouter.ai/), sprawdź dostępność i koszt wybranego modelu oraz obsługę narzędzi; zapytania są
rozliczane przez dostawcę. BYOK nie wymaga logowania GitHub do inferencji. Dane rozmowy i wywołań są wysyłane do dostawcy.

```powershell
Copy-Item src\P0.Start\env.example src\P0.Start\.env
# W .env wpisz OPENROUTER_API_KEY i OPENROUTER_MODEL, np. openai/gpt-4o-mini.
.\src\P0.Start\run-openrouter.ps1  # cztery kroki GitHub i jeden OpenRouter, bez serwera
.\src\P0.Start\run-openrouter.ps1 -Model 'anthropic/claude-sonnet-4'  # model zamiast OPENROUTER_MODEL
dotnet run --project src/P0.Start -- --wszystkie --openrouter  # równoważne uruchomienie
.\src\P0.Start\run-server.ps1 -OpenRouter  # osobny przykład z serwerem i OpenRouter
.\src\P0.Start\run-server.ps1 -OpenRouter -Tryb coding-agent -Model 'anthropic/claude-sonnet-4'
# Można też użyć innego wariantu runtime:
dotnet run --project src/P0.Start -- --openrouter --demo
dotnet run --project src/P0.Start -- --openrouter --demo-osobne
```

`.env` w `src/P0.Start` jest ignorowany przez Git. Aplikacja szuka go w tym projekcie, idąc w górę od katalogu roboczego;
uruchamiaj `dotnet run` z repozytorium lub jego podkatalogu. Skrypt ustawia katalog repozytorium samodzielnie. Format to
`NAZWA=wartość`, opcjonalnie w pojedynczych albo podwójnych cudzysłowach; komentarz zajmuje całą linię, bez interpolacji
zmiennych. Zmienne środowiskowe mają pierwszeństwo przed plikiem, a `--model`/`-Model` przed `OPENROUTER_MODEL`.
Brak klucza lub modelu jest błędem. Nie podawaj klucza w CLI ani nie umieszczaj go w repozytorium.

W `SessionSetup.Create` wyłączamy `GitHub.Capi` i konfigurujemy połączenie w `Inference.Providers`:
`Type = "openai"`, `BaseUrl = "https://openrouter.ai/api/v1"`, `WireApi = "completions"` i klucz.
W `Inference.Models` rejestrujemy model, a sesja wybiera go przez wewnętrzny alias `openrouter/selected-model`.
Do API OpenRouter trafia oryginalny identyfikator (np. `openai/gpt-6-luna`) zapisany w `WireModel`.
Dla innego dostawcy zmień endpoint, typ/protokół i sposób uwierzytelniania zgodnie
z jego API; identyfikator modelu musi odpowiadać jego katalogowi. Zobacz [dokumentację BYOK SDK](https://github.com/microsoft/copilot-sdk/blob/main/dotnet/README.md).
Używaj zaufanego serwera runtime: klient przekazuje mu konfigurację dostawcy i klucz; TCP przykładu jest przeznaczone
wyłącznie do lokalnego, zaufanego środowiska.

## Kod

| Plik | Zawartość |
|---|---|
| `StartArguments.cs` | opcje CLI (`--tryb`, `--runtime`, `--host`, `--port`, `--token`/`P0_TOKEN`, `--model`, polecenie `serwer`) |
| `ClientSetup.cs` | `CopilotClientOptions`: tryb + połączenie z runtime dla klienta (`ForRun`) i właściciela wspólnego runtime (`ForServer`) |
| `SessionSetup.cs` | `CreateSessionOptions`: allow-lista z narzędziem `podaj_godzine` w trybie `Empty`, polityka zgód `ReadOnlyPolicy` |
| `ExampleSequence.cs` | jedna funkcja uruchamiająca wszystkie przykłady kolejno i przerywająca przy błędzie |
| `StartExample.cs` | przebieg wielu sesji we wspólnym runtime i wznowienie, serwer, komunikaty błędów |
| `SeparateRuntimesExample.cs` | osobne runtime i katalogi danych na sesję, zatrzymanie i wznowienie |
| `OpenRouterSettings.cs` | odczyt `.env` i konfiguracja klucza/modelu BYOK |
| `run-server.ps1` | start i zatrzymanie zewnętrznego serwera oraz klienta |
| `run-openrouter.ps1` | lokalna sekwencja z dodatkowym przykładem OpenRouter |
| `Program.cs` | wejście: parsowanie argumentów, katalog danych runtime, Ctrl+C |

Katalog danych runtime (sesje, logowanie) to `%LOCALAPPDATA%\AzureClub.Examples\copilot`, wspólny z pozostałymi przykładami
i osobny od Copilot CLI. Tryb `Empty` wymaga go dla runtime zarządzanego przez klienta.

## Testy

```powershell
dotnet test tests/P0.Start.Tests                                   # testy jednostkowe bez modelu
dotnet test tests/P0.Start.Tests --filter Category=Integracja      # scenariusze z prawdziwym modelem
```

Testy z modelem obejmują: `empty` w procesie, `empty` w procesie potomnym, `coding-agent` z wbudowanymi narzędziami,
dwóch klientów na wspólnym runtime oraz rozdzielenie historii i wznowienie sesji zarówno we wspólnym, jak i w osobnych runtime.

## Co dalej

- przykład 2 (`src/P2.Ksef`) — tryb `Empty` w skali: tysiące krótkich sesji, typowany wynik, walidator,
- przykład 3 (`src/P3.Tickets`) — sesja jako trwały zasób (`sessionFs`, wznawianie w innej instancji),
- przykład 4 (`src/P4.Factory`) — `CodingAgent` z runtime w kontenerze przez TCP i sesje w chmurze GitHub.
