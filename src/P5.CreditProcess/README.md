# Przykład 5 — Kredyt od wniosku do umowy (Microsoft Agent Framework + Durable Task)

Proces kredytowy jako **workflow**: deterministyczne kroki w kodzie, kroki agentowe na modelu z katalogu Copilot
(ten sam `CreditAgent` co w przykładzie 1, przez `ProjectReference` do `Credit.Agent`), decyzje ludzi jako `RequestPort`.
Ten sam graf działa w pamięci (z checkpointami) i na **Durable Task** (emulator DTS) — po awarii wznawia się bez powtarzania ukończonych kroków.

## Mapa agentów i kodu

Kroki agentowe są rejestrowane jako executory grafu Agent Framework, a właściwe sesje Copilot SDK tworzy implementacja `CopilotSteps`.

| Agent / krok agentowy | Rejestracja w workflow | Narzędzia | Definicja harnessu |
|---|---|---|---|
| `AnalizaDokumentow` | [`CreditWorkflow.cs` — `DocumentAnalysisExecutor` i krawędź fan-out](./CreditWorkflow.cs#L18-L34) | `list_docs`, `read_doc` oraz skill `polityka-kredytowa` — [wspólna konfiguracja `CreditAgent`](../Credit.Agent/CreditAgent.cs#L121-L177) | [`Steps.cs` — `CreditAgent` w trybie `Analysis`](./Steps.cs#L28-L57), [`CreditAgent.cs` — persony i konfiguracja sesji](../Credit.Agent/CreditAgent.cs#L79-L101) |
| `Operat` | [`CreditWorkflow.cs` — `AppraisalExecutor`](./CreditWorkflow.cs#L19-L34) | `list_docs`, `read_doc` zawężone do D5 — [`Steps.cs`](./Steps.cs#L60-L70) | [`Steps.cs` — prompt, `SessionOptions` i krótka sesja](./Steps.cs#L60-L85) |
| `ProjektUmowy` | [`CreditWorkflow.cs` — `DraftContractExecutor` i krawędź po decyzji](./CreditWorkflow.cs#L25-L43) | Brak narzędzi; wejściem jest przygotowany przez kod `LetterContext` | [`Steps.cs` — wybór promptu i wspólny harness pisarza](./Steps.cs#L87-L88), [`WriteAsync`](./Steps.cs#L114-L126) |
| `PismoOdmowne` | [`CreditWorkflow.cs` — `RejectionLetterExecutor` i krawędź po decyzji](./CreditWorkflow.cs#L26-L44) | Brak narzędzi; wejściem jest przygotowany przez kod `LetterContext` | [`Steps.cs` — wybór promptu i wspólny harness pisarza](./Steps.cs#L90-L91), [`WriteAsync`](./Steps.cs#L114-L126) |

## Graf

```mermaid
flowchart LR
    P[Przyjecie] --> A[AnalizaDokumentow<br/>agent, Mode.Analysis]
    P --> O[Operat<br/>sesja, read_doc tylko D5]
    P --> B[Bik<br/>kod]
    A --> S
    O --> S
    B --> S[Scoring<br/>fan-in, Credit.Domain]
    S -- w polityce --> DA[[DecyzjaAnalityka]]
    S -- poza polityką --> K[[Komitet]]
    DA --> R[Rozstrzygniecie]
    K --> R
    R -- tak --> PU[ProjektUmowy<br/>Copilot + liczby z kodu]
    R -- nie --> PO[PismoOdmowne<br/>Copilot + liczby z kodu]
    PU --> AK[[Akceptacja]]
    PO --> AK
    AK --> W[Wysylka → out/p5/wniosek/]
```

`[[…]]` — `RequestPort` (czeka na człowieka; skrzynka `/skrzynka`). Liczby (kwota, rata, DTI, LTV) liczy i wstawia kod; model pisze tylko tekst bez cyfr (walidator `CopilotSteps.NoDigits`).

## Uruchomienie

Wymagania: .NET 10, zalogowany GitHub Copilot, dla wariantu trwałego emulator DTS:

```powershell
podman run -d --name dtsemulator -p 8080:8080 -p 8082:8082 mcr.microsoft.com/dts/dts-emulator:latest
dotnet run --project src/P5.CreditProcess -- start W-2026-0412            # Durable Task
dotnet run --project src/P5.CreditProcess -- start W-2026-0412 --inproc   # w pamięci, checkpointy plikowe
dotnet run --project src/P5.CreditProcess -- worker W-2026-0412           # po awarii: wznowienie i podłączenie skrzynki
```

Opcje: `--przypomnienie=<s>` (domyślnie 2 dni = 172800 s), `--bez-zgody` (brak zgody BIK), `--url=`. Połączenie z DTS: zmienna `DURABLE_TASK_SCHEDULER_CONNECTION_STRING` (domyślnie emulator lokalny).
Skrzynka decyzji: <http://localhost:5300/skrzynka> (Razor Pages); do skryptów API: `GET /api/skrzynka`, `POST /api/skrzynka/{id}` (JSON `Decision` albo `Acceptance`).
Wyniki: `out/p5/<wniosek>/` — `historia.jsonl`, `decyzje.jsonl`, `sesje.jsonl`, `przypomnienia.jsonl`, `umowa.md` albo `pismo-odmowne.md`, `wynik.json`.
Ślady: OTLP → Aspire (`http://localhost:18888`); spany `krok.*` → `wniosek.ocena` → `persona.*` → `narzedzie.*`.

## Scenariusz W-2026-0412

1. Analiza + operat + BIK równolegle → scoring: kwota 420 000 zł, **LTV 75,0%**, **DTI 51,4%** → poza polityką → **Komitet**.
2. Komitet: „tak, 250 000 zł” → **DTI 39,5%**, **LTV 44,6%** → projekt umowy.
3. Akceptacja dokumentu → wysyłka (`umowa.md`).

## Testy

- `dotnet test tests/P5.CreditProcess.Tests` — jednostkowe z fałszywymi krokami agentowymi (bez modelu), skrzynka, przypomnienia.
- `dotnet test tests/P5.CreditProcess.Tests --filter Category=Integracja` — cały proces na prawdziwym modelu (in-process), z asercją zagnieżdżenia spanów.

## Kryteria 7.7

| # | Status | Dowód |
|---|---|---|
| 1 | spełnione (ręcznie) | kill procesu przy oczekiwaniu na Komitet, `worker`, dalszy przebieg; `sesje.jsonl`: AnalizaDokumentow=1, Operat=1 |
| 2 | spełnione | krawędzie zależą od `CreditAssessment.Scoring` (kod) i decyzji człowieka, nie od tekstu agentów |
| 3 | spełnione | `decyzje.jsonl` (autor, czas, uzasadnienie) + `historia.jsonl` |
| 4 | spełnione | `przypomnienia.jsonl` po 30 s (`--przypomnienie=30`) |
| 5 | spełnione | `umowa.md` (Markdown, bez PDF), `historia.jsonl`, `wynik.json` |
| 6 | spełnione | tylko `ProjectReference` do `Credit.Agent` |
| 7 | spełnione | model wyłącznie przez `CopilotFactory`; brak kluczy/endpointów w konfiguracji |

## Odstępstwa od specyfikacji i ograniczenia

- Krawędzie po `Rozstrzygniecie` (`ResolutionExecutor`) zależą też od `Decision.Kind` (decyzja człowieka jest wejściem). „Tak, inna kwota” przelicza scoring kodem w `ResolutionExecutor`; poza polityką → pismo odmowne (bez ponownego Komitetu).
- Brak portów „UzupelnienieDokumentow” i „PytanieAgenta”: pytania otwarte rozstrzygają zapisane decyzje analityka.
- **Fan-in różni się między runtime’ami**: w pamięci bariera dostarcza wyniki pojedynczo, na Durable — jako tablicę; `ScoringExecutor` obsługuje oba kształty (zbiera gałęzie w `galezie.json`).
- Licznik sesji liczy wykonania kroku, nie próby: krok agentowy ponawia turę (do 3 razy) po błędzie narzędzia lub gdy analiza pomija dochód z działalności mimo zapisanej decyzji o jego udziale.
- Durable: serializacja JSON (camelCase); skrzynka czyta oczekujące `RequestPort` ze statusu instancji (`pendingEvents`) i odpowiada zdarzeniem zewnętrznym o nazwie portu. Po restarcie znika licznik czasu przypomnienia (liczony od ponownego podłączenia). Przypomnienie realizuje `BackgroundService`, nie timer orkiestracji.
- Tryb `--inproc` zapisuje checkpointy do plików, ale nie ma polecenia wznowienia z checkpointu — wznawianie po awarii dotyczy wariantu Durable.
- Zgoda BIK przychodzi flagą wejścia i jest rejestrowana w `CustomerConsents`; umowa tylko w Markdown.
- Wynik modelu bywa niedeterministyczny; test integracyjny ma ponowienia w kroku, ale może rzadko zawieść (429, błąd narzędzia).
