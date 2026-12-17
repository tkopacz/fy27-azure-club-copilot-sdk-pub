# P1.Credit — przykład 1: wniosek kredytowy

Konsola analityka (Spectre.Console) nad agentem kredytowym `Credit.Agent` (Copilot SDK 2.0.10, tryb `Empty`). Agent czyta dokumenty wniosku `W-2026-0412` (D1–D5), zadaje pytanie analitykowi, pilnuje zgody klienta na BIK, liczy scoring narzędziem `credit_score` i zwraca typowaną `Recommendation` z dosłownymi cytatami. **Decyzję zawsze podejmuje analityk** (`Decyzja: analityk`).
Wszystkie liczby (rata, dochód, DTI, maks. rata i kwota) liczy kod C# z `Credit.Domain`; model przekazuje fakty i cytaty. Dane są syntetyczne.

Prompty, persony, hooki, skill, walidator i audyt są w bibliotece `src/Credit.Agent` (opis architektury i kontrakt dla przykładu 5: [src/Credit.Agent/README.md](../Credit.Agent/README.md)). Ten projekt dokłada tylko konsolę.

## Mapa agentów i kodu

| Agent | Rejestracja / utworzenie | Narzędzia | Definicja harnessu |
|---|---|---|---|
| Koordynator kredytowy | [`CreditApp.cs` — utworzenie `CreditAgent` i otwarcie sesji](./CreditApp.cs#L74-L79) | [`CreditAgent.cs` — złożenie zestawu narzędzi dla trybu `Console`](../Credit.Agent/CreditAgent.cs#L121-L145), [`CreditTools.cs` — implementacje narzędzi](../Credit.Agent/CreditTools.cs#L37-L127) | [`CreditAgent.cs` — `CreateSessionOptions`, skill, hooki, interakcja i start sesji](../Credit.Agent/CreditAgent.cs#L79-L115) |
| Persona `dokumenty` | [`CreditAgent.cs` — dodanie definicji persony do `options.Agents`](../Credit.Agent/CreditAgent.cs#L87-L101) | `list_docs`, `read_doc` oraz skill `polityka-kredytowa` — [definicje i ograniczenie zakresu wniosku](../Credit.Agent/CreditTools.cs#L44-L75) | [`CreditAgent.cs` — `CustomAgentConfig` persony i ukrycie jej narzędzi przed koordynatorem](../Credit.Agent/CreditAgent.cs#L167-L203) |
| Persona `polityka` | [`CreditAgent.cs` — rejestracja persony dla trybu `Console`](../Credit.Agent/CreditAgent.cs#L181-L194) | `credit_score` oraz skill polityki — [definicja deterministycznego scoringu](../Credit.Agent/CreditTools.cs#L77-L127) | [`CreditAgent.cs` — prompt, narzędzia i skill persony](../Credit.Agent/CreditAgent.cs#L181-L203) |

## Wymagania i uruchomienie

- .NET 10 SDK, konto GitHub z Copilot zalogowane w `gh` (jak w [README głównym](../../README.md)).
- Dane: `dotnet run --project dane/Generator -- --wszystko` (repozytorium zawiera już wygenerowane `dane/kredyt/`).

```powershell
dotnet run --project src/P1.Credit -- W-2026-0412
```

Domyślnie program jest w pełni interaktywny: pytanie agenta o działalność krótszą niż 12 miesięcy pojawia się jako `SelectionPrompt` („uwzględnić 50%” / „nie uwzględniać”), a po turze 1 program czeka na polecenie (`TextPrompt`): `zgoda W-2026-0412` rejestruje zgodę klienta na BIK, `pomoc`, `koniec`.

### Przebieg bez klawiatury (testy, nagrania)

```powershell
dotnet run --project src/P1.Credit -- W-2026-0412 --auto-analityk "uwzględnić 50%" --polecenia "zgoda W-2026-0412"
dotnet run --project src/P1.Credit -- W-2026-0412 --auto-analityk "nie uwzględniać" --polecenia "zgoda W-2026-0412" --out out/W-2026-0412-nie
```

| Opcja | Znaczenie |
|---|---|
| `W-2026-0412` | numer wniosku (bez niego: jedyny dostępny albo wybór z listy) |
| `--auto-analityk <odpowiedź>` / `P1_AUTO_ANALITYK` | stała odpowiedź na pytania agenta (widoczna w konsoli i w audycie) |
| `--polecenia "a; b"` / `P1_POLECENIA` | skrypt poleceń analityka; po jego wyczerpaniu program kończy pracę (ocena wstępna) |
| `--dane <katalog>` | katalog danych (domyślnie `Kredyt:SciezkaDanych` = `dane/kredyt`) |
| `--out <katalog>` | katalog wyników (domyślnie `out/<wniosek>`) |
| `--tura <s>` | limit czasu jednej tury (domyślnie `Kredyt:TuraSekundy`) |
| `--pomoc` | opis opcji |

Konsola nieinteraktywna (przekierowane wejście/wyjście) bez `--auto-analityk` kończy się błędem (kod 1) — agent nie miałby kogo zapytać. Kody wyjścia: `0` — rekomendacja zapisana (także wstępna, gdy analityk zakończył bez zgody), `1` — błędne argumenty lub nieznany wniosek, `2` — „do ręcznej analizy” (tura się nie powiodła albo rekomendacja nie przeszła walidatora), `130` — Ctrl+C.

## Scenariusz (3.10)

```mermaid
sequenceDiagram
    participant A as Analityk (konsola)
    participant H as Host (P1.Credit)
    participant K as Koordynator
    participant D as persona dokumenty
    participant P as persona polityka
    H->>K: Ocenić wniosek W-2026-0412 (tura 1)
    K->>D: task → list_docs, read_doc ×N (fakty z cytatami)
    K->>A: ask_user: działalność < 12 mies. → „uwzględnić 50%”
    K--xH: bik_report → hook: deny (brak zgody)
    K->>P: task → credit_score (420 000 zł i alternatywa)
    K-->>H: Rekomendacja (tura 1, bez BIK) → walidator → konsola
    A->>H: zgoda W-2026-0412
    H->>K: Zgoda na BIK zarejestrowana;
    K->>K: bik_report (1 wywołanie) → dwa dodatkowe zobowiązania
    K->>P: task → credit_score → DTI 51,4% i 250 000 zł → 39,5%
    K-->>H: Rekomendacja (tura 2) → walidator → konsola, out/W-2026-0412/
```

Podczas pracy konsola pokazuje na żywo wywołania narzędzi (`> dokumenty: read_doc`), zakończenia person i odmowy hooków (`x koordynator: bik_report — odmowa hooka: …`) — to ten sam dziennik, który trafia do `audyt.jsonl`.

Wyniki w `out/<wniosek>/`: `rekomendacja.json` (po każdej poprawnej turze; ostatnia wersja = wynik końcowy), `audyt.jsonl` (kasowany przy starcie), `zgody.json` (kopia robocza: przebieg zawsze startuje bez zgody, a `dane/kredyt/zgody.json` nie jest zmieniany).

### Wynik z przebiegu na żywo (prawdziwy model)

`--auto-analityk "uwzględnić 50%"`, tura 1 + tura 2 ≈ 1 min 43 s:

```
  x koordynator: bik_report — odmowa hooka: Brak zarejestrowanej zgody klienta na zapytanie BIK.
Pytanie agenta: Działalność gospodarcza rozpoczęła się 2.03.2026, czyli trwała krócej niż 12 miesięcy … Czy uwzględnić 50% przychodu z działalności?
Odpowiedź analityka (automatyczna): uwzględnić 50%
…
Zarejestrowano zgodę klienta na zapytanie BIK dla W-2026-0412.
│ Rata                       │         3 022,27 zł │         1 798,97 zł │
│ Dochód uwzględniony        │        10 340,15 zł │        10 340,15 zł │
│ DTI (limit)                │ 51,4% (limit 40,0%) │ 39,5% (limit 40,0%) │
│ Maks. rata w limicie DTI   │         1 846,06 zł │         1 846,06 zł │
│ Maks. kwota w limicie DTI  │       256 543,78 zł │       256 543,78 zł │
│ Rozważyć kwotę do 250 000 zł.
Decyzja: analityk
Audyt: out\W-2026-0412\audyt.jsonl (59 wpisów); wywołań BIK: 1.
```

Wariant „nie uwzględniać”: dochód 8 240,15 zł, **DTI 64,5%**, kwota alternatywna mieści się w polityce (model zaproponował 130 000 zł) — rekomendacja negatywna dla 420 000 zł.

## Konfiguracja (`appsettings.json`, zmienne środowiskowe `Sekcja__Klucz`)

| Klucz | Domyślnie | Znaczenie |
|---|---|---|
| `Kredyt:SciezkaDanych` | `dane/kredyt` | katalog danych (względny od korzenia repozytorium) |
| `Kredyt:TuraSekundy` | `120` | limit tury bez czasu oczekiwania na odpowiedź analityka (`ask_user`); po nim `AbortAsync` i status „przerwano” |
| `Kredyt:BudzetSesji` | brak | budżet AI Credits na sesję (`execution.limits`) |
| `Model:Nazwa`, `Telemetria:*`, `Limity:*` | wspólne | jak w [README głównym](../../README.md); `Telemetria__Wlaczona=false` wyłącza eksport OTLP |

Tura 1 na prawdziwym modelu trwa zwykle 1–1,5 min (10+ wywołań `read_doc`, persona `polityka`, `ask_user`), więc limit 120 s jest bliski; przy wolniejszym modelu/sieci podnieś `Kredyt__TuraSekundy` (testy integracyjne używają 240 s).

## Kryteria akceptacji (3.12 i 3.13)

| Nr | Kryterium | Status | Dowód |
|---|---|---|---|
| 3.12-1 | tabela z 3.3 (rata 3 022,27 zł; dochód 10 340,15 zł; DTI 43,0/51,4/53,9/64,5%; maks. rata 1 846,06 zł; maks. kwota 256 543,78 zł; 250 000 zł → 1 798,97 zł i 39,5%) | spełnione | `tests/Credit.Domain.Tests` |
| 3.12-2 | bez zgody `bik_report` nie wykonuje się (licznik BIK = 0, odmowa hooka w dzienniku) | spełnione | testy hooków i test integracyjny agenta; live: wpis `hook`/`deny` dla `bik_report` w turze 1 |
| 3.12-3 | cytaty występują na wskazanych stronach; ręcznie zmieniony cytat odrzucany | spełnione | `ValidatorTests`; live: rekomendacje przeszły walidator |
| 3.12-4 | liczby scoringu = wynik `credit_score` z sesji | spełnione | `Validator` + `ToolCallRecorder`, test integracyjny |
| 3.12-5 | persona `dokumenty` bez `credit_score` i `bik_report` | spełnione | test integracyjny na modelu + hook; w audycie `list_docs`/`read_doc` tylko u persony `dokumenty` |
| 3.12-6 | „nie uwzględniać” → DTI 64,5% | spełnione | integracyjne testy agenta i P1; live (wariant) |
| 3.12-7 | audyt: każde wywołanie narzędzia, decyzja hooka, odpowiedź analityka | spełnione | `CreditAgentIntegrationTests`; live: 59 wpisów (25 hooków, 24 narzędzia, 1 analityk) |
| 3.13-1 | ten sam walidator w obu trybach | spełnione | testy walidatora (`Recommendation` i `AnalysisResult`) |
| 3.13-2 | tryb `Analiza` bez `bik_report`, `credit_score`, `ask_user` | spełnione | test integracyjny agenta + testy hooków |
| 3.13-3 | kontrakt dla przykładu 5 opisany | spełnione | [src/Credit.Agent/README.md](../Credit.Agent/README.md), „Kontrakt dla przykładu 5” |

## Testy

```powershell
dotnet test tests\P1.Credit.Tests --filter "Category!=Integracja"     # konsola, polecenia, przebieg (bez modelu)
dotnet test tests\P1.Credit.Tests --filter "Category=Integracja"      # cały program na prawdziwym modelu (2 scenariusze, kilka minut)
```

Testy konsoli używają własnej implementacji `IAnsiConsole` ze sterowanym wejściem (klawisze), więc `SelectionPrompt` i `TextPrompt` są sprawdzane bez terminala.

## Rozbieżności względem specyfikacji

Szczegóły w [README agenta](../Credit.Agent/README.md). W skrócie: natywne `ask_user` zamiast `zapytaj_analityka`; `task`, `ask_user`, `skill` w allow-liście trybu `Empty`; odmowa hooka to błąd narzędzia w SDK; dane wniosku w prompcie; konsola pokazuje DTI w punktach procentowych; zgody pracują na kopii w `out/`.
