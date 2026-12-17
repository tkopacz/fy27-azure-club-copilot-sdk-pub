# Przykład 2 — Faktury z KSeF

Masowość: **40 faktur, 12 krótkich sesji na jednym runtime**. Reguły w kodzie zdejmują z agenta to, co da się policzyć
deterministycznie; agent dekretuje tylko pozostałe faktury, a jego odpowiedź jest typowana (`Posting`) i sprawdzana
walidatorem w C#. Przesłanie: **nie wszystko wymaga agenta, a tam, gdzie agent jest potrzebny, sesja na rekord jest tania
i przewidywalna.**

Firma przykładowa: *Contoso Sklep sp. z o.o.* odbiera z KSeF faktury zakupowe w strukturze FA(3) (XML) i dekretuje je na
konta oraz MPK według polityki z `skills/dekretacja/SKILL.md`. Dane są w całości syntetyczne (NIP-y z prefiksem `000`,
fikcyjne nazwy).

## Mapa agentów i kodu

W przykładzie działa jeden typ agenta, ale każda faktura wymagająca modelu dostaje własną, krótką sesję.

| Agent | Rejestracja / utworzenie | Narzędzia | Definicja harnessu |
|---|---|---|---|
| Agent dekretujący fakturę | [`Orchestrator.cs` — utworzenie narzędzi i sesji dla faktury](./Orchestrator.cs#L177-L180) | [`KsefTools.cs` — `plan_kont`, `mpk`, `dostawca`, `historia_dostawcy`](./KsefTools.cs#L63-L76) | [`CopilotSessionFactory.cs` — allow-lista, skill `dekretacja` i `CreateSessionAsync`](./CopilotSessionFactory.cs#L15-L24) |

## Co pokazuje

- jeden `CopilotClient` (runtime w procesie) i **sesja na fakturę** (`await using`) w `Parallel.ForEachAsync` (domyślnie 6 naraz),
- tryb `Empty`, jawna allow-lista narzędzi, cztery narzędzia tylko do odczytu (`SkipPermission`), `OnRequest` → odmowa,
- skill `dekretacja` z polityką rachunkowości zamiast promptu w kodzie,
- `TypedTurn.TurnAsync<Posting>` (biblioteka `Shared`): `SendAndWaitAsync<T>` + **jedna poprawka w tej samej sesji** po błędzie walidacji,
- LargeOutput (2000 B), `AbortAsync` po 60 s, budżet kosztu na sesję (`Execution.Limits`),
- OpenTelemetry: span `faktura` z dziećmi dla każdego narzędzia i metryki; tabela na żywo (Spectre.Console `Live`).

## Wymagania

- .NET 10 SDK, zalogowane konto GitHub Copilot (`copilot` / `gh auth login`) — runtime jest dołączony do pakietu SDK,
- opcjonalnie Aspire Dashboard (`http://localhost:18888`, OTLP gRPC `4317`) do oglądania śladów i metryk; bez niego
  program działa normalnie (eksport OTLP jest best-effort).

## Uruchomienie

```powershell
# 1. Dane (deterministyczne, ziarno 20261217; wynik jest commitowany w dane/ksef)
dotnet run --project dane/Generator -- --ksef

# 2. Pełny przebieg: 40 faktur, 6 sesji naraz
dotnet run --project src/P2.Ksef -- --inbox dane/ksef/inbox --rownolegle 6

# 3. Testy: jednostkowe (bez modelu) i integracyjne (prawdziwy model)
dotnet test tests/P2.Ksef.Tests --filter "Category!=Integracja"
dotnet test tests/P2.Ksef.Tests --filter "Category=Integracja"
```

Wyniki: `out/dekretacje.jsonl` (linia na fakturę), `out/raport.md` (podsumowanie i tabela), `out/zdarzenia/*.jsonl`
(dziennik zdarzeń sesji, po jednym pliku na fakturę agenta).

W terminalu interaktywnym program rysuje tabelę na żywo (numer, dostawca, ścieżka, status, czas). Przy przekierowanym
wyjściu albo z `--logi` wypisuje zwykłe logi liniowe.

### Opcje

| Opcja | Znaczenie |
|---|---|
| `--inbox <katalog>` | katalog z plikami FA(3) (domyślnie `dane/ksef/inbox`) |
| `--dane <katalog>` | katalog słowników: `dostawcy.csv`, `plan-kont.csv`, `mpk.csv`, `historia-dekretacji.csv` |
| `--rownolegle <N>` | liczba jednoczesnych sesji (domyślnie 6, `Limity:MaksRownolegle`) |
| `--spowolnij <narzędzie>=<czas>` | opóźnia narzędzie, np. `historia_dostawcy=90s` (pokaz `AbortAsync`); można powtarzać |
| `--limit-tury <sekundy>` | limit czasu tury (domyślnie 60 s, `Limity:TuraSekundy`) |
| `--tylko <numery>` | tylko wskazane faktury, np. `FA/2026/11/0160` |
| `--wyjscie <katalog>` | katalog wyników (domyślnie `out`) |
| `--logi` | logi liniowe zamiast tabeli na żywo |

### Konfiguracja (`appsettings.json`)

| Klucz | Domyślnie | Uwagi |
|---|---|---|
| `Model:Nazwa` | `auto` | `auto` wybiera model dynamicznie (w przebiegach: `gpt-6-luna` / `gpt-6.1-terra`) |
| `Telemetria:OtlpEndpoint` | `http://localhost:4317` | eksport spanów i metryk aplikacji (gRPC) |
| `Telemetria:OtlpRuntimeEndpoint` | `http://localhost:4318` | OTLP HTTP runtime — jego spany (`github-copilot`) łączą się w jeden ślad ze spanem `faktura` |
| `Limity:TuraSekundy` | 60 | po przekroczeniu `AbortAsync`, faktura do kolejki |
| `Limity:MaksRownolegle` | 6 | |
| `Limity:LargeOutputBajty` | 2000 | próg, powyżej którego runtime przycina wynik narzędzia |
| `Limity:BudzetSesjiAiCredits` | 30 | `Execution.Limits.MaxAiCredits`; **runtime wymaga minimum 30 AI Credits** (mniejsza wartość kończy się błędem `session.create`) |

## Architektura

```mermaid
flowchart TD
    X["inbox/*.xml (FA(3))"] --> R["Fa3Reader (C#)"]
    R --> G["SupplierRules (C#)"]
    G -- "znany dostawca, wszystkie pozycje pasują do reguły" --> D1["Dekretacja — ścieżka: reguła (bez modelu)"]
    G -- "waluta ≠ PLN" --> K["Kolejka księgowej (bez modelu)"]
    G -- "reszta: 12 faktur" --> S["Sesja SDK (Empty) na fakturę<br/>narzędzia: plan_kont, mpk, dostawca, historia_dostawcy<br/>skill: dekretacja"]
    S --> T["TypedTurn.TurnAsync&lt;Posting&gt;<br/>(jedna poprawka w tej samej sesji)"]
    T --> W["Validator (C#, 5 reguł)"]
    D1 --> W
    W -- "OK i pewność ≥ 0,9" --> A["Akceptacja zbiorcza"]
    W -- "błędy / niska pewność / niezgodność sum / timeout" --> K
    A --> O["out/dekretacje.jsonl, out/raport.md"]
    K --> O
```

```mermaid
sequenceDiagram
    participant O as Orchestrator
    participant C as CopilotClient (jeden)
    participant S as Sesja faktury
    participant N as Narzędzia (odczyt)
    participant V as Validator
    O->>C: CreateSessionAsync (Empty, allow-lista, limity) — na fakturę
    C-->>O: sesja
    O->>S: SendAndWaitAsync<Posting>(prompt, limit 60 s)
    S->>N: dostawca / historia_dostawcy / plan_kont / mpk
    N-->>S: JSON (historia przycięta przez LargeOutput)
    S-->>O: Posting
    O->>V: Check(invoice, posting)
    alt błąd modelu
        O->>S: poprawka (ta sama sesja, raz)
        S-->>O: Posting
        O->>V: Check
    end
    alt przekroczony czas tury
        O->>S: AbortAsync → kolejka księgowej
    end
    O->>S: DisposeAsync (sesja zamknięta)
```

### Podział faktur w pokazie (40)

| Ścieżka | Faktur | Sesji |
|---|---|---|
| reguła w C# (Adventure Works Nieruchomości, Litware Energia, Northwind Leasing, Woodgrove Telekom, Proseware Hosting) | 27 | 0 |
| waluta ≠ PLN (Adatum, EUR, `FA/2026/11/0157`) → kolejka | 1 | 0 |
| agent | 12 | 12 |

Przypadki pokazowe wśród 12 faktur agenta: `0147` Wingtip IT (3 pozycje: 010-04 / 402-03 / 402-05, MPK IT),
`0152` Tailspin Serwis (konto wycofane 402-09 → następca 402-01), `0160` Northwind Logistyka (historia 500 dekretacji →
LargeOutput), `0163` Fabrikam (suma pozycji ≠ `P_13_1` → kolejka bez poprawki), `0171` (nowy dostawca, „Usługa wg umowy
12/2026” → niska pewność → kolejka) i 7 faktur typowych.

### Walidator

1. Każdy wiersz faktury ma dokładnie jedną pozycję dekretacji (`NrWiersza` 1…n, bez powtórzeń).
2. Konto istnieje i jest aktywne; MPK istnieje i jest aktywne (puste MPK jest błędem tylko, gdy konto wymaga MPK; podane MPK jest sprawdzane zawsze).
3. `KwotaNetto` = `P_11` wiersza; suma pozycji = suma netto faktury (tolerancja 0,01 zł).
4. Próg środków trwałych 10 000 zł netto za sztukę — **stosowany do towarów** (jednostka miary inna niż „usł.”): towar powyżej progu na koncie kosztowym albo do progu na 010-* to błąd. Usługa o wysokiej cenie jednostkowej (np. subskrypcja 7 500 zł) nie jest środkiem trwałym.
5. `Pewnosc` w przedziale [0; 1].

Niezgodność sum na fakturze (`P_13_1`) to błąd danych, nie modelu: faktura trafia do kolejki bez poprawki.

## Telemetria

- Span `faktura` (atrybuty: `numer`, `sprzedawca`, `sciezka`, `status`, `powody`) → dziecko `agent.tura` → dzieci
  `narzedzie.<nazwa>` dla każdego wywołania narzędzia (źródło `AzureClub.Examples`). SDK dodaje własne spany
  `copilot.tool_handler`, a runtime (przez `OtlpRuntimeEndpoint`) swoje `github-copilot` — wszystkie w jednym śladzie.
- Metryki (meter `AzureClub.Examples`): `ksef.faktury` (wg ścieżki i statusu), `ksef.tura.czas` (histogram, status
  `Ok`/`BladWalidacji`/`Timeout`), `ksef.poprawki`, `ksef.sesje.utworzone`, `ksef.sesje.otwarte`, `ksef.sesje.przerwane`.

## Scenariusz pokazu

1. `dotnet run --project dane/Generator -- --ksef` — te same 40 faktur za każdym razem (dwa uruchomienia = te same bajty).
2. `dotnet run --project src/P2.Ksef -- --inbox dane/ksef/inbox --rownolegle 6` — tabela na żywo: 27 faktur „reguła”
   znika w ułamku sekundy (bez modelu), 12 wierszy „agent” rusza po 6 naraz.
3. Podsumowanie: 36 akceptacji zbiorczych, 4 do kolejki (0147 — nowy dostawca, pewność < 0,9; 0157 — EUR; 0163 —
   niezgodność sum; 0171 — brak MPK/niska pewność). Liczba sesji = 12.
4. `--tylko FA/2026/11/0160` — LargeOutput: historia 500 dekretacji (~22 000 tokenów) trafia do modelu jako 938 B.
5. `--spowolnij historia_dostawcy=90s --limit-tury 8 --tylko FA/2026/11/0160` — tura przerwana `AbortAsync`, faktura w
   kolejce („przekroczony czas tury”), proces kończy się po kilkunastu sekundach, a nie po 90 s.
6. Aspire Dashboard → *Traces* → `p2-ksef: faktura FA/2026/11/0147`; *Metrics* → `ksef.faktury`.

## Kryteria akceptacji

| # | Kryterium | Status | Dowód |
|---|---|---|---|
| 1 | Reguły nie tworzą sesji; liczba sesji = liczba faktur agenta = 12 | spełnione, zweryfikowane | test integracyjny `Kryterium_1_…` (pełny przebieg na żywo): sesje utworzone / zamknięte / otwarte = 12 / 12 / 0; test jednostkowy z fałszywą fabryką; metryka `ksef.sesje.utworzone` = 12 |
| 2 | `0147`: wiersz 1 → 010-04, 2 → 402-03, 3 → 402-05, MPK IT | spełnione, zweryfikowane | test integracyjny `Criterion_2_…` (poprawki: 0) i pełny przebieg (poprawki: 1); faktura trafia do kolejki, bo nowy dostawca daje pewność 0,82–0,88 < 0,9 (zgodnie z polityką) |
| 3 | Konto nieaktywne nigdy w akceptacji | spełnione, zweryfikowane | test walidatora `Inactive_account_is_never_accepted` (odpowiedź podstawiona) |
| 4 | Wynik `historia_dostawcy` dla Northwind Logistyka mieści się w LargeOutput | spełnione, zweryfikowane | dziennik zdarzeń: w kontekście modelu 938 B (limit 2000 B), ~311 tokenów; oryginał ~22 061 tokenów (500 wpisów); `large_output_threshold_bytes` = 2000 |
| 5 | `--spowolnij historia_dostawcy=90s`: `AbortAsync`, faktura w kolejce, brak otwartych sesji | spełnione, zweryfikowane | test `Criterion_5_…` (limit tury 8 s): status `Timeout`, `AbortAsync` = 1, sesje 1 / 1 / 0; `SendAndWaitAsync<T>` po limicie rzuca `System.TimeoutException: SendAndWaitAsync timed out after 00:00:08`; proces kończy się po ~14 s |
| 6 | Ślad OTel: span faktury z dziećmi dla każdego narzędzia | spełnione, zweryfikowane | test z eksporterem w pamięci (`Each_call_creates_child_span_of_invoice_span`) oraz Aspire Dashboard: `faktura` → `agent.tura` → `narzedzie.*` + `copilot.tool_handler` + spany runtime |

Poza zakresem weryfikacji na żywo: **wyczerpanie budżetu AI Credits** (runtime wymaga minimum 30 AIC na sesję, typowa
faktura zużywa 0,06–0,8 AIC, więc limit nie jest osiągalny w pokazie). Obsługa zdarzenia
`SessionLimitsExhaustedRequestedEvent` (anulowanie → kolejka księgowej) jest zaimplementowana, ale niewywołana na żywo.
Równoległość powyżej 6 nie była sprawdzana.

## Typowy wynik pełnego przebiegu

```text
Faktury w skrzynce: 40
Ścieżka: reguła (bez modelu): 27
Ścieżka: agent: 12
Ścieżka: kolejka księgowej (bez modelu): 1
Akceptacja zbiorcza: 36
Do kolejki księgowej (łącznie): 4
Sesje: utworzone / zamknięte / otwarte: 12 / 12 / 0
Czas przebiegu: ~35–40 s, tokeny ~206–212 tys. wejściowych / ~7,2 tys. wyjściowych, ~3,4–3,9 AI Credits
```

Liczby modelu (pewność, poprawki, czas) zmieniają się między przebiegami; stałe są podział na ścieżki i liczba sesji.

## Układ projektu

| Plik | Rola |
|---|---|
| `Fa3Reader.cs`, `Invoice.cs` | XML FA(3) → rekord `Invoice`, prompt faktury |
| `SupplierRules.cs` | reguły dostawców i routing (próg pewności 0,9) |
| `Validator.cs`, `Posting.cs` | typ wyniku i 5 reguł walidacji |
| `KsefTools.cs`, `ReferenceData.cs`, `Phrase.cs`, `Csv.cs` | narzędzia `plan_kont`, `mpk`, `dostawca`, `historia_dostawcy` (zakres w domknięciu na bieżącą fakturę) |
| `Orchestrator.cs`, `CopilotSessionFactory.cs` | `Parallel.ForEachAsync`, sesja na fakturę, tura, `AbortAsync`, budżet |
| `KsefMetrics.cs` | metryki OpenTelemetry |
| `ProgressView.cs`, `KsefResults.cs` | tabela na żywo / logi liniowe, `dekretacje.jsonl`, `raport.md` |
| `prompts/*.md` | prompt systemowy, zasady, zadanie |
| `../../skills/dekretacja/SKILL.md` | polityka rachunkowości |
| `../../dane/Generator/KsefData*.cs` | generator danych (`--ksef`) |
