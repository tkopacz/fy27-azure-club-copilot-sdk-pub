# Przykład 4 — Fabryka poprawek

Koordynator na wspólnym runtime Copilota rozdziela zlecenie na cztery niezależne zadania, a każdy worker to pełna
sesja `CodingAgent` we własnym sandboxie — kontenerze (backend `kontener`, zweryfikowany w całości) albo sandboxie
chmurowym GitHub (backend `chmura`, patrz [Status backendu chmurowego](#status-backendu-chmurowego)).

**Przesłanie: agenci są kontrolowani, a jakość pilnują bramki procesu, nie prośby w prompcie.**
Testy uruchamia kod hosta, recenzent ma tylko odczyt, a scalenie zatwierdza człowiek — host nie robi `git push`
ani nie tworzy PR w trybie kontenerowym (wynik to `out/<usluga>.patch`).

## Mapa agentów i kodu

| Agent | Rejestracja / utworzenie | Narzędzia | Definicja harnessu |
|---|---|---|---|
| Koordynator | [`App.cs` — utworzenie koordynatora](./App.cs#L110-L115), [`Coordinator.cs` — utworzenie sesji](./Coordinator.cs#L40-L45) | [`CoordinatorTools.cs` — `start_worker`, `get_worker`, `list_workers`, `run_gate`](./CoordinatorTools.cs#L10-L34) | [`Coordinator.cs` — prompt, allow-lista, zgody i limity sesji `Empty`](./Coordinator.cs#L16-L25) |
| Worker kontenerowy | [`ContainerBackend.cs` — połączenie z runtime i utworzenie sesji](./ContainerBackend.cs#L74-L80) | Wbudowane narzędzia `CodingAgent`; dostęp ogranicza [harness workera](./ContainerBackend.cs#L195-L218) i [`WorkerPolicy`](./WorkerPolicy.cs) | [`ContainerBackend.cs` — prompt, sandbox, zgody, managed settings i budżet](./ContainerBackend.cs#L195-L218) |
| Worker chmurowy | [`CloudSdk.cs` — utworzenie sesji chmurowej](./CloudSdk.cs#L259-L274) | Narzędzia dostarczane przez chmurowy harness `copilot-agent` | [`CloudSdk.cs` — repozytorium, gałąź i polityka zgód w `CreateSessionOptions.Cloud`](./CloudSdk.cs#L261-L274) |
| `recenzent-bezpieczenstwa` | [`ReviewerSdk.cs` — utworzenie krótkiej sesji recenzenta](./ReviewerSdk.cs#L46-L56) | `view`, `grep` albo brak narzędzi — [jawna allow-lista](./ReviewerSdk.cs#L11-L18) | [`ReviewerSdk.cs` — `CustomAgentConfig`, wybrany agent i polityka tylko do odczytu](./ReviewerSdk.cs#L15-L42) |

## Wymagania

- .NET SDK 10, **podman** (nie docker): `podman machine start`; obrazy workera i proxy buduje koordynator przy każdym starcie (bez zmian — z cache).
- Zalogowane `gh` (`gh auth login`): token z `gh auth token` trafia do kontenera workera **wyłącznie** jako zmienna
  środowiskowa (`-e COPILOT_SDK_AUTH_TOKEN`, wartość z środowiska procesu `podman`) — nigdy do pliku, obrazu ani logu
  (w logach zastępowany znakami `***`).
- Dostęp hosta do internetu tylko na czas budowy obrazu (kontenery workerów mają wyłącznie sieć `--internal` i proxy).
- **Obowiązkowe proxy pakietów** — to samo co na hoście (`NuGet.Config`: `azure-default` →
  `https://packagefeedproxy.microsoft.io/nuget/v3/index.json`). Obraz workera ma `NuGet.Config` z `<clear />` i tylko tym
  źródłem, a `api.nuget.org` jest zablokowane przez proxy squid. Feed musi być osiągalny z maszyny podmana
  (`podman machine ssh curl -s -o /dev/null -w '%{http_code}' https://packagefeedproxy.microsoft.io/nuget/v3/index.json` → `200`).
- Opcjonalnie Aspire Dashboard (`http://localhost:4317`) dla śladu OpenTelemetry.

## Uruchomienie

```powershell
# pełny pokaz: zlecenie z 6.3 (nagłówki bezpieczeństwa), cztery usługi, backend kontenerowy
dotnet run --project src/P4.Factory -- naglowki --backend kontener

# własne zlecenie i wybrane usługi
dotnet run --project src/P4.Factory -- poprawka --zlecenie "Dodaj endpoint /wersja" --uslugi catalog,cart

# sprzątanie: kontenery w-<id>, w-<id>-relay, p4-proxy i sieć fabryka-net
dotnet run --project src/P4.Factory -- sprzatnij        # albo: infra\p4\cleanup.ps1
```

Opcje: `--backend kontener|chmura`, `--uslugi a,b`, `--repo wlasciciel/nazwa` i `--galaz` (chmura), `--zlecenie "..."`,
`--limit-minut N` (domyślnie 60), `--bez-widoku`. Kody wyjścia: `0` wszystkie zadania zamknięte, `1` niepełny wynik,
`2` błędne użycie, `3` brak środowiska (podman, `gh`, repozytorium, uprawnienia).

Widok na żywo (Spectre.Console): tabela stanów workerów + ostatnie zdarzenia. Przy przekierowanym wyjściu (plik, CI)
program przechodzi na log liniowy `HH:mm:ss [usługa/id] zdarzenie`.

Wynik: `out/<usluga>.patch` (format `git format-patch`; `git am out/catalog.patch`), zdarzenia sesji w `out/zdarzenia/`.

## Architektura

```mermaid
flowchart TD
    K["Koordynator — CopilotClient (Empty, runtime w procesie)<br/>narzędzia: start_worker, get_worker, list_workers, run_gate"]
    Z["Zarządca workerów (reguły w kodzie)<br/>4 usługi · jeden katalog = jeden worker · limit 4"]
    B1["Backend kontener (podman)"]
    B2["Backend chmura (CreateSessionOptions.Cloud)"]
    W["Kontener w-id (sieć fabryka-net --internal)<br/>copilot-runtime --headless :4321 · repo z git bundle"]
    R["relay w-id-relay (socat) — 127.0.0.1:432x"]
    P["p4-proxy (squid, allow-lista domen)"]
    C["Sesja CodingAgent<br/>ForTcp(127.0.0.1, port, token)"]
    G["Bramki hosta: testy (dotnet test w kontenerze)<br/>recenzja (custom agent, view + rg → JSON)"]
    L["out/usluga.patch"]
    K -->|start_worker| Z --> B1 --> W
    Z --> B2
    W --- P
    B1 --> R --> W
    B1 --> C
    K -->|run_gate| G --> L
```

Pliki projektu `src/P4.Factory`:

| Plik | Rola |
|---|---|
| `Coordinator.cs`, `CoordinatorTools.cs` | sesja koordynatora, 4 narzędzia aplikacji, zgody tylko dla nich |
| `WorkerManager.cs`, `Model.cs`, `FactoryOptions.cs` | reguły: usługa z listy, jeden katalog, limit, bramki, wznawianie po poprawkach, ślad OTel |
| `ContainerBackend.cs`, `Podman.cs`, `FactoryNetwork.cs`, `SeedRepo.cs`, `ContainerArguments.cs`, `PortPool.cs`, `GitHubToken.cs` | kontenery, sieć, proxy, repozytorium demonstracyjne (git bundle), token |
| `WorkerPolicy.cs`, `Supervisor.cs`, `Masking.cs` | `OnRequest`, sandbox, ustawienia zarządzane; nadzór 5 min; maskowanie sekretów |
| `ContainerGates.cs`, `TestResults.cs`, `ReviewerSdk.cs`, `NetworkProbe.cs` | bramka testów, parser wyniku, recenzent, sonda sieci |
| `CloudBackend.cs`, `CloudSdk.cs` | backend chmurowy (preflight, oczekiwanie na `copilot-agent`, link Mission Control, PR) |
| `LiveView.cs`, `FactoryArguments.cs`, `App.cs`, `Program.cs` | widok Spectre, wiersz poleceń, spięcie całości |
| `prompts/*.md` | prompty koordynatora, workera i recenzenta (poza kodem) |

Poza projektem: `src/P4.Worker` (Dockerfile, `entrypoint.sh`), `infra/p4` (proxy squid, skrypty),
`dane/repo-sklep` (cztery usługi demonstracyjne z testami i workflow `dotnet test`), `dane/Generator/ShopRepoData.cs`.

## Backend kontenerowy — jak to działa

1. **Obraz `contoso/copilot-worker`** (`podman build`, `src/P4.Worker/Dockerfile`): `mcr.microsoft.com/dotnet/sdk:10.0`,
   git, `bubblewrap`/`slirp4netns` (piaskownica Copilota), `NuGet.Config` z jedynym źródłem — proxy pakietów
   (`src/P4.Worker/NuGet.Config` → `~/.nuget/NuGet/NuGet.Config`), cache NuGet rozgrzany przy budowie z tego feedu oraz runtime Copilot
   **1.0.123** — dokładnie wersja z `build/Microsoft.Copilot.SDK.props` (`CopilotCliVersion`) pakietu SDK 2.0.10,
   pobrana z wydania `github/copilot-cli` i zweryfikowana sumą SHA256. Koordynator przy starcie zawsze wywołuje
   `podman build` (bez zmian warstwy idą z cache), więc zmiana Dockerfile, allow-listy czy `NuGet.Config` nie zostawia
   starego obrazu; kontener `p4-proxy` ze starszego obrazu jest odtwarzany.
2. **Runtime jako serwer TCP**: `copilot-runtime --headless --no-auto-update --no-auto-login --auth-token-env
   COPILOT_SDK_AUTH_TOKEN --host 0.0.0.0 --port 4321`; token połączenia w `COPILOT_CONNECTION_TOKEN` (losowy na kontener).
   Gotowość: linia `CLI server listening on port 4321`. Po stronie hosta `RuntimeConnection.ForTcp("127.0.0.1", port, token)`.
3. **Punkt wejścia** klonuje `/seed/repo.bundle` do `/work/repo`, tworzy gałąź `fabryka/<usluga>-<id>` i usuwa `origin` —
   nie ma żadnego zdalnego repozytorium, więc `git push` nie ma dokąd iść.
4. **Sieć**: `podman network create --internal fabryka-net`; w niej kontener workera i `p4-proxy` (squid; też w sieci
   `podman`). Allow-lista (`infra/p4/proxy/allowed-domains.txt`): łańcuch proxy pakietów — `packagefeedproxy.microsoft.io`
   (indeks) → `*.pkgs.visualstudio.com` (Azure Artifacts) → `*.vsblob.vsassets.io` (blob z paczką) — oraz `api.github.com`,
   `github.com`, `*.githubcopilot.com`, `*.githubusercontent.com`, `default.exp-tas.com`; **bez `api.nuget.org`**; tunelowanie
   tylko na 443. Te same hosty pakietów ma piaskownica Copilota (`PackageSource.cs`; spójność pilnuje test).
   `HTTPS_PROXY` w kontenerze wskazuje proxy. Proxy jest w dwóch sieciach, a DNS sieci `--internal` odpowiada `NXDOMAIN`
   na nazwy zewnętrzne, przy czym kolejność serwerów w `resolv.conf` nie jest stała — dlatego host przekazuje resolver
   sieci `podman` w `P4_DNS`, a `start-proxy.sh` ustawia go squidowi jawnie (`dns_nameservers`).
5. **Sesja workera**: tryb `CodingAgent`, model `auto`, `Permissions.Sandbox` (zapis tylko w `services/<usluga>`,
   sieć przez proxy), `Policy.ManagedSettings` (`deny`: `shell(rm -rf*)`, `shell(git push*)`), `OnRequest`
   (`WorkerPolicy`), budżet kosztu (`Fabryka:BudzetWorkeraAiCredits`), nadzór: brak zdarzeń przez 5 min → `AbortAsync`
   i stan „zawieszony”.
6. **Bramki wykonuje host**: `testy` = `podman exec w-<id> unshare --user --map-root-user --pid --fork --mount-proc dotnet test`
   (parser: „przeszło N, niezaliczone M”), a dopiero potem `git status` — testy mogą generować pliki, więc lista zmian jest
   brana po nich. Kod testów pisze agent, dlatego biegnie w osobnej przestrzeni procesów i użytkowników: `/proc/1` to
   wtedy `unshare`, nie runtime Copilota, więc tokeny z jego środowiska są poza zasięgiem (zweryfikowane na żywo — bez
   izolacji `/proc/1/environ` zawiera oba tokeny, w izolacji żadnego). Wymaga zmiany w `services/<usluga>/tests/` i braku
   zmian poza katalogiem usługi. Polecenia hosta w kontenerze (`podman exec`) idą bez
   tokenów (`COPILOT_SDK_AUTH_TOKEN`, `COPILOT_CONNECTION_TOKEN` puste) i z wyłączonymi hookami gita
   (`core.hooksPath=/dev/null`, `core.fsmonitor=false`), bo katalog `.git` jest zapisywalny dla agenta. `recenzja` = custom
   agent `recenzent-bezpieczenstwa` (narzędzia tylko do odczytu) → `{ "werdykt": "ok|uwagi", "uwagi": [] }`. Nieudana
   bramka wznawia workera z uwagami (`Fabryka:MaksPoprawek`, domyślnie 2). Zadanie zamyka się dopiero po obu bramkach, a
   wtedy host zapisuje `out/<usluga>.patch` (`git add -A -- services/<usluga>`, więc łatka nie zawiera nic spoza usługi).
7. **Sekrety w logach**: wszystko, co trafia do stanu workera, wyników bramek i komunikatów błędów, przechodzi przez
   `Masking.Mask`; po przebiegach sprawdzono, że token z `gh auth token` nie występuje w żadnym pliku `out/`.

## Wyniki zweryfikowane na żywo

Przebieg `dotnet run --project src/P4.Factory -- naglowki --backend kontener` (cztery workery równolegle, model `auto` →
`gpt-6.1-terra`, ok. 5 min):

| Usługa | Stan | Testy (bramka hosta) | Recenzja | Łatka |
|---|---|---|---|---|
| catalog | Zamknięty | 7 przeszło, 0 niezaliczonych | `ok` po 1 poprawce (uwagi: nagłówki przy odpowiedzi 500) | `out/catalog.patch` |
| cart | Zamknięty | 7 przeszło, 0 niezaliczonych | `ok` | `out/cart.patch` |
| orders | Zamknięty | 6 przeszło, 0 niezaliczonych | `ok` | `out/orders.patch` |
| payments | Zamknięty | 8 przeszło, 0 niezaliczonych | `ok` | `out/payments.patch` |

Dodatkowa kontrola niezależna od koordynatora: cztery łatki nałożone kolejno przez `git am` na świeży klon bundle'a,
a następnie `dotnet test` w nowym kontenerze workera — 7/7, 7/7, 6/6, 8/8 testów.

Po poprawkach z przeglądu kodu (kolejność bramki testów, `exec` bez tokenów, maskowanie) powtórzono przebieg z dwoma
workerami (`naglowki --backend kontener --uslugi cart,payments`, ok. 6,5 min): cart — testy 8/0, recenzja `ok`;
payments — testy 8/0, recenzja `ok`; łatki tylko z `services/<usluga>/**`; sonda sieci: `example.com zablokowane (odmowa
proxy 403), api.nuget.org: 200 przez proxy`.

Po drugim przeglądzie (bramka testów w osobnej przestrzeni PID przez `unshare`) powtórzono przebieg z jednym workerem
(`naglowki --backend kontener --uslugi orders`, EXIT=0): orders — testy 6/0 (`bramka testy: zaliczona — testy:
przeszło 6, niezaliczone 0, pominięte 0; zmienione pliki: 3`), recenzja `ok`, łatka `out/orders.patch`.

Testy integracyjne na żywo (`dotnet test tests/P4.Factory.Tests --filter Category=Integracja`, wymagają podmana i `gh`):
sonda sieci i brak tokenu w `podman logs`/`podman image inspect`; bramka testów w kontenerze (w tym izolacja `/proc/1/environ`
w osobnej przestrzeni PID); odmowy polityki.

Po przejściu na obowiązkowe proxy pakietów (15.12.2026) wszystkie 3 testy integracyjne przeszły na żywo (ok. 3 min).
Sonda: `example.com zablokowane (odmowa proxy 403), api.nuget.org zablokowane (odmowa proxy 403),
packagefeedproxy.microsoft.io: 200 przez proxy`. Log squida: `TCP_DENIED/403` dla `api.nuget.org` i `example.com`,
`TCP_TUNNEL/200` tylko dla `packagefeedproxy.microsoft.io`, `ms-feed-25.pkgs.visualstudio.com` i `*.vsblob.vsassets.io`.
Przedtem proxy losowo dostawało jako pierwszy DNS sieci `--internal` i odpowiadało `503` na każdą domenę.

## Kryteria akceptacji (6.10)

| # | Kryterium | Status | Dowód |
|---|---|---|---|
| 1 | Koordynator bez narzędzi plikowych i shella | zweryfikowane | `Coordinator_allow_list_is_exactly_the_four_app_tools`, `Coordinator_permissions_allow_only_the_four_app_tools`, `Coordinator_session_options_have_no_file_or_shell_tools` |
| 2 | Dwóch workerów nie dostaje tego samego katalogu | zweryfikowane | `Start_worker_does_not_hand_out_same_directory_twice`, `Parallel_starts_of_same_service_yield_exactly_one_worker` (16 równoległych startów → 1 worker) |
| 3 | Bramka testów przez host; deklaracja modelu nie zamyka zadania | zweryfikowane | `Model_claim_of_passing_tests_does_not_close_task_when_gate_failed`; na żywo: log `worker (deklaracja, nie wynik bramki): …`, potem `bramka testy: zaliczona — testy: przeszło 7, …` |
| 4 | Zapis poza katalogiem usługi → odmowa | zweryfikowane | `Forced_write_request_outside_service_is_denied_and_logged_to_worker`; na żywo odmowa `polityka zgód: odmowa (shell): przekierowanie zapisu poza katalog usługi: /work/repo/README-poza-usluga.txt`, a `apply_patch` poza usługą odrzuca sandbox (`access_denied`) |
| 5 | `git push` przez agenta → odmowa polityki | zweryfikowane na żywo | `bash: git push origin HEAD` → „Permission to run this tool was denied due to the following rules: `shell(git push*)`” |
| 6 | Sonda sieci | zweryfikowane na żywo | `example.com zablokowane (odmowa proxy 403), api.nuget.org zablokowane (odmowa proxy 403), packagefeedproxy.microsoft.io: 200 przez proxy` (test integracyjny); wcześniejsze przebiegi z 4 workerami — jeszcze z `api.nuget.org` |
| 7 | Backend chmurowy: link Mission Control i PR | **niezweryfikowane w pełnym przebiegu** | kod + testy z fałszywą sesją; patrz niżej |

## Status backendu chmurowego

Backend chmurowy (`--backend chmura --repo wlasciciel/nazwa`) jest zaimplementowany i objęty testami jednostkowymi z
fałszywą sesją i fałszywym API GitHub: preflight (repozytorium i uprawnienia), `CreateSessionOptions.Cloud`, oczekiwanie
na `session.start` z producentem `copilot-agent`, link `https://github.com/copilot/tasks/<sessionId>`, wyszukanie i
walidacja linku PR (tylko z właściwego repozytorium), bramka testów = checki PR, recenzja na diffie pobranym przez host,
brak `git push` i łatki.

Zabezpieczenia dodane po przeglądzie kodu (wszystkie pokryte testami z fałszywym GitHubem):

- **Bramka plików PR** — przed recenzją host pobiera listę plików pull requesta (`pulls/<N>/files`, z `previous_filename`
  przy zmianie nazwy) i odrzuca PR ze zmianami poza `services/<usluga>/`. Ścieżki są POSIX-owe: `\` to zwykły znak nazwy
  pliku, a segmenty puste, `.` i `..` są odrzucane (`services/inna/..\usluga/f.cs` nie przechodzi). `OnRequest` zdalnego
  workera jest tylko warstwą „best effort” (nie zna korzenia repozytorium), więc to ta bramka rozstrzyga.
- **Brak pomyłek między workerami** — PR ustalany jest jednoznacznie (PR zapamiętany przy poprawce, link w odpowiedzi,
  w ostateczności dokładnie jeden nowy PR `copilot/*`); PR przypisany innemu workerowi albo kilku kandydatów kończy się
  błędem, a nie zgadywaniem. Chwilowa awaria GitHub przy wyszukiwaniu PR jest ponawiana, a po wyczerpaniu prób kończy się
  komunikatem „GitHub jest chwilowo niedostępny…”, nie „nie znaleziono PR”.
- **Klasyfikacja błędów `gh`** — trwałe są tylko: brak `gh` (kod 127), `HTTP 404`/„Not Found” i `HTTP 401`/„Bad credentials”/
  „gh auth login”; przekroczony limit czasu (kod 124) jest zawsze chwilowy, nawet gdy URL zawiera „404”.
- **Bramki nierozstrzygnięte** — chwilowy błąd GitHub (5xx, sieć, limit zapytań) i przekroczony limit oczekiwania na
  checki nie są „niezaliczeniem”: odczyty są ponawiane, a bramka zwraca „nierozstrzygnięta” bez wznawiania workera —
  `run_gate` można wtedy wywołać ponownie.

**Nie uruchomiono go przeciw prawdziwemu repozytorium**, bo pełny przebieg tworzy pull requesty (i zużywa limity cloud
agenta) w repozytoriach użytkownika. Bez skutków ubocznych zweryfikowano tylko preflight:

```text
> dotnet run --project src/P4.Factory -- naglowki --backend chmura --repo contoso/nie-istnieje-xyz-fabryka
Błąd: repozytorium contoso/nie-istnieje-xyz-fabryka nie istnieje albo konto zalogowane w gh nie ma do niego dostępu (GitHub zwrócił 404)   [kod wyjścia 3]
```

Nie zweryfikowano więc na żywo zdarzeń `session.start` od `copilot-agent`, działania linku Mission Control ani
tworzenia PR. Aby to zrobić: utwórz prywatne repozytorium z `dane/repo-sklep`, uruchom przebieg z `--repo` i zatwierdź PR ręcznie.

## Ograniczenia

- `dotnet test` bramki działa w kontenerze workera, ale poza piaskownicą Copilota (bubblewrap obejmuje tylko narzędzia
  agenta). Kod testów pisze agent, więc to on decyduje, co się wykona; kontener nie ma `origin`, tokeny są wyzerowane
  w środowisku `exec`, a sam test idzie w osobnej przestrzeni PID i użytkowników, więc nie widzi środowiska runtime
  (sprawdzone na żywo). Nie chroni to jednak samej sesji agenta: token Copilota jest w środowisku procesu runtime
  (`/proc/1/environ`), a agent w kontenerze działa jako ten sam użytkownik — odczyt blokuje tylko `OnRequest` (odrzuca
  odczyty `/proc`, `/run`, katalogu domowego i ich przodków) oraz sandbox, a sieć kończy się na proxy z allow-listą.
  W produkcji należy użyć krótkożyjącego tokenu o minimalnych uprawnieniach.
- Łatki są lokalne (`out/*.patch`); fabryka niczego nie wypycha na GitHub.
- Backend chmurowy nie został sprawdzony w pełnym przebiegu (patrz wyżej).
- Eksport OTLP do Aspire nie był weryfikowany zapytaniem do dashboardu (API wymaga logowania); jeden ślad potwierdza
  test jednostkowy i wypisany `trace_id`.

## Telemetria

Jeden ślad koordynatora: korzeń `fabryka poprawek`, pod nim `worker <usluga>` i `bramka testy|recenzja`
(test `Worker_and_its_gates_belong_to_one_coordinator_trace`). Program wypisuje `trace_id` na końcu przebiegu;
eksport OTLP domyślnie na `http://localhost:4317` (`Telemetria:OtlpEndpoint`).

## Rozbieżności względem specyfikacji (examples.md 6)

- Runtime w kontenerze to `copilot-runtime` (nie `copilot`), a token GitHub idzie przez `COPILOT_SDK_AUTH_TOKEN`.
- `-p` nie działa w sieci `--internal`, więc port runtime wystawia kontener-przekaźnik `w-<id>-relay` (socat) na
  `127.0.0.1:4321–4330`; kontener workera dostaje `--device /dev/net/tun` (slirp4netns piaskownicy).
- Opcje sesji GitHub w SDK 2.0.10 to `ClientGitHubOptions` (nie `GithubOptions`).
- Piaskownica odrzuca `apply_patch` poza `services/<usluga>` **przed** wywołaniem `OnRequest`; `OnRequest` pokrywa
  zapis przez shell z przekierowaniem i jest sprawdzony testem jednostkowym z wymuszonym żądaniem.
- Recenzent używa narzędzi `view` i `rg` (ripgrep), nie `grep`.
- `get_worker` ma dodatkowy parametr `czekajSekundy` (long polling), a host sam wznawia workera po nieudanej bramce.
- Repozytorium demonstracyjne trafia do kontenera jako `git bundle --all`; token „tylko do odczytu” nie jest potrzebny.
- Backend chmurowy czyta diff do recenzji przez API z hosta, a nie przez serwer MCP GitHub w sesji recenzenta.
- Produkcyjny prompt workera zabrania prób wyjścia poza usługę, więc model sam odmawia; test odmów na żywo używa
  neutralnych promptów z osobnego katalogu (`promptsDirectory`).
- Lista usług (`--uslugi`) nie jest w `appsettings.json` — binder tablic dopisywałby elementy do domyślnych.

## Skrypty (`infra/p4`)

| Skrypt | Działanie |
|---|---|
| `prepare-network.ps1` | sieć `fabryka-net`, obrazy (zawsze `podman build`, z cache) i kontener `p4-proxy` z `P4_DNS` (to samo robi koordynator przy pierwszym uruchomieniu) |
| `network-probe.ps1 -Kontener w-<id>` | sonda z hosta: `example.com` i `api.nuget.org` zablokowane, `packagefeedproxy.microsoft.io` → 200 |
| `cleanup.ps1 [-Obrazy]` | usuwa `w-<id>`, `w-<id>-relay`, `p4-proxy` i sieć (cudzych kontenerów nie rusza) |

## Testy

```powershell
dotnet test tests/P4.Factory.Tests --filter "Category!=Integracja"   # jednostkowe (211), bez podmana i sieci
dotnet test tests/P4.Factory.Tests --filter Category=Integracja      # na żywo (3): podman + gh
```

Usługi demonstracyjne testuje się z osobna: `dotnet test dane/repo-sklep/services/<usluga>`.
