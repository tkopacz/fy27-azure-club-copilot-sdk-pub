# Credit.Agent — agent kredytowy wspólny dla przykładów 1 i 5

Biblioteka z agentem kredytowym (Copilot SDK 2.0.10, tryb `Empty`): persony, skill, narzędzia, hooki, interakcja z analitykiem, walidator cytatów i audyt.
Używają jej **przykład 1** (`P1.Credit`, tryb `Mode.Console`, w audycie `Konsola`) oraz **przykład 5** (tryb `Mode.Analysis`, w audycie `Analiza`, przez `ProjectReference`; przykład 5 nie ma własnej kopii promptów, narzędzi ani hooków).
Obliczenia (rata, dochód, DTI, LTV) wykonuje wyłącznie C# z `Credit.Domain` — model przekazuje fakty i cytaty, nie liczby.

## Architektura

```mermaid
flowchart TD
    Host["Host (P1.Credit / przykład 5)"] -->|OpenSessionAsync / AnalyzeAsync| Agent[CreditAgent]
    Agent --> Koord["Koordynator (prompt: Tożsamość + Zasady + tryb)"]
    Koord -->|task| Dok["persona dokumenty<br/>list_docs, read_doc"]
    Koord -->|task| Pol["persona polityka<br/>credit_score"]
    Koord -->|bezpośrednio| BIK["bik_report, rejestr_zgod"]
    Koord -->|ask_user| An["IAnalyst"]
    Hooki["Hooki: OnPreToolUse / OnPostToolUse / OnSubagentStop"] -.audyt, zgoda BIK, zakres person.-> Koord
    Agent --> Wal["Validator: cytaty, liczby = credit_score, decyzja"]
```

| Tryb | `Mode.Console` (przykład 1) | `Mode.Analysis` (przykład 5) |
|---|---|---|
| persony | `dokumenty`, `polityka` | `dokumenty` |
| narzędzia | `list_docs`, `read_doc`, `credit_score`, `bik_report`, `rejestr_zgod` | `list_docs`, `read_doc` |
| pytania | natywne `ask_user` → `IAnalyst` | brak; pytania zwracane jako `OpenQuestion` |
| hooki | zgoda BIK (deny), zakres person, audyt | zakres person, audyt |
| wynik | `Recommendation` | `AnalysisResult` |

### Persony, skill i hooki w trybie `Empty` — zweryfikowane na prawdziwym modelu

- Persony to `SessionAgentOptions.Definitions` (`CustomAgentConfig { Name, Description, Prompt, Tools, Skills }`). Koordynator deleguje wbudowanym narzędziem **`task`** — musi być w allow-liście (`task`, `skill` i w trybie `Mode.Console` także `ask_user`).
- Persona widzi tylko narzędzia z własnego `Tools`: persona `dokumenty` nie ma dostępu do `credit_score` ani `bik_report` (kryterium 5; hook `OnPreToolUse` dodatkowo odmawia i zapisuje to w audycie).
- Narzędzia person są ukryte przed koordynatorem (`Default.ExcludedTools`): koordynator nie czyta dokumentów ani nie liczy scoringu sam.
- Odmowa hooka (np. `bik_report` bez zgody: „Brak zarejestrowanej zgody klienta na zapytanie BIK.”) nie wykonuje narzędzia. SDK raportuje ją jako błąd narzędzia — agent klasyfikuje ją osobno (identyfikatory odmów hooka ≠ błąd narzędzia) i nie uznaje za błąd tury.
- Natywne `ask_user` (`SessionInteractionOptions.OnUserInputRequest`) działa — wariant zastępczy `zapytaj_analityka` nie był potrzebny.

## Skill

`skills/polityka-kredytowa/SKILL.md` zawiera politykę (limity DTI/LTV, udziały dochodów, minimum 12 miesięcy działalności), rodzaje faktów (`FactKind`) i kody pytań (`QuestionCodes`). Ładowany natywnym narzędziem `skill`.

## Dane wniosku w prompcie

Dokumenty D1–D5 nie zawierają okresu ani oprocentowania kredytu, więc koordynator dostaje w prompcie systemowym sekcję „Dane wniosku” z systemu wniosków (kwota, okres, oprocentowanie, data, cel — bez danych osobowych klienta).

## Kontrakt dla przykładu 5

Poniższe API jest stabilne; przykład 5 używa go przez `ProjectReference` do `src/Credit.Agent` (a typy domenowe przez `Credit.Domain`).

### Tryb `Mode.Analysis`

```csharp
var factory  = new CopilotFactory(options);                     // jeden na proces (Shared)
var services = new CreditServices(Repo.Data("kredyt"));         // dokumenty, polityka, BIK, zgody
var agent    = new CreditAgent(factory, services, CreditAgent.Mode.Analysis, audit: new Audit(auditPath));

TurnResult<AnalysisResult> turn = await agent.AnalyzeAsync("W-2026-0412", ct);   // sesja → jedna tura → walidator → zamknięcie sesji
if (turn.Status == TurnStatus.Ok)
{
    AnalysisResult analysis = turn.Value!;
    // analysis.Facts         — IReadOnlyList<Fact>: rodzaj, opis, kwota?, Source { DocId, Page, Quote }
    // analysis.Incomes       — IReadOnlyList<DocumentIncome>: dochody z dokumentów (kwota z cytatu, bez udziałów)
    // analysis.Liabilities   — IReadOnlyList<DocumentLiability>: rata (Amount) albo limit karty (Limit)
    // analysis.OpenQuestions — IReadOnlyList<OpenQuestion { Code, Description, Options }>, np. DZIALALNOSC_PONIZEJ_12M
}
```

- `CreditAgent(CopilotFactory, CreditServices, Mode, Audit? = null, IAnalyst? = null, promptsDirectory? = null, skillsDirectory? = null)` — w trybie `Mode.Analysis` analityk jest ignorowany; w trybie `Mode.Console` jest wymagany.
- `CreditAgent.AnalyzeAsync(applicationId, ct)` → `TurnResult<AnalysisResult>` (tryb `Mode.Analysis`; w `Mode.Console` rzuca `InvalidOperationException`). `AgentSession.AnalyzeAsync` robi to samo w sesji otwartej przez `OpenSessionAsync`.
- `AnalysisResult` przechodzi przez ten sam `Validator` co `Recommendation`: każdy `Source.Quote` musi występować dosłownie (po normalizacji) na wskazanej stronie dokumentu; jedna automatyczna poprawka w tej samej sesji, potem `TurnStatus.ValidationError`.
- W trybie `Mode.Analysis` nie ma `bik_report`, `credit_score` ani `ask_user` (hook odmawia, audyt to rejestruje). Pytania, których nie rozstrzyga dokument, wracają jako `OpenQuestion`; kody: `QuestionCodes.BusinessUnder12M`, `MissingIncomeDocument`, `DocumentMismatch`, opcje odpowiedzi: `QuestionCodes.AnswerInclude50`, `AnswerExclude`.
- `AnalystDecisions.Load(creditDirectory, applicationId)` / `services.Decisions(applicationId)` czyta `dane/kredyt/<wniosek>/decyzje-analityka.json` (`DZIALALNOSC_PONIZEJ_12M: "uwzględnić 50%"`); `BusinessShare()` zwraca `0.5m`, `0m` albo `null` (brak decyzji) — dzięki temu proces z przykładu 5 nie zatrzymuje się na pytaniu w scenariuszu pokazu.
- `CreditAgent.SessionCount` — licznik otwartych sesji Copilot (wznowiony proces nie powinien otwierać nowej sesji dla ukończonego kroku).

### Usługi

| Typ | Rola |
|---|---|
| `CreditServices(creditDirectory, consentsPath = null, resetConsents = false)` | skład: `Documents`, `Policy`, `Bik`, `Consents`, `Decisions(applicationId)` |
| `Documents` | `List(applicationId)` (`DocumentInfo { Id, Name, PageCount }`), `Page(applicationId, docId, page)` / `TryPage(...)` (`DocumentPage`), `Application(applicationId)`, `Narrow("D5")` — widok ograniczony do wskazanych dokumentów; błędy jako `DocumentError` |
| `Validator(Documents, CreditPolicy? = null)` | `CheckQuotes(applicationId, IEnumerable<Source>)` (przykład 5: cytat z operatu), `Check(AnalysisResult, applicationId)`, `Check(Recommendation, applicationId, ToolCallRecorder)`; zwracają listę błędów (pusta = OK) |
| `Validators.QuoteOnPage<T>(documents, applicationId, sources)` | gotowy `Func<T, IReadOnlyList<string>>` do `session.TurnAsync` (walidator cytatów dla dowolnego typu wyniku) |
| `BikService` | usługa testowa BIK z licznikiem `CallCount`; `Report(applicationId)` → `BikEntry[]` (`bik.json`) |
| `CustomerConsents` | `HasBikConsent`, `RegisterBik`, `Read`; stan w pliku `zgody.json`; `CustomerConsents.WithReset(pattern, file)` kopiuje stan wyjściowy (bez zgody) |
| `Audit` | JSONL: wpisy `hook`, `narzedzie`, `persona`, `analityk`, `host`; argumenty i wyniki tylko jako SHA-256 |
| `IAnalyst` | `AnswerAsync(AnalystQuestion, ct)`; `AutomaticAnalyst` do testów |

### Narzędzie `read_doc` zawężone do wskazanych dokumentów

```csharp
// przykład 5, OperatExecutor: sesja z jednym narzędziem read_doc ograniczonym do operatu (D5)
var readDoc = CreditTools.ReadDoc(services.Documents, applicationId, allowed: ["D5"]);
var listDocs = CreditTools.ListDocs(services.Documents, applicationId, allowed: ["D5"]);
```

Odczyt innego dokumentu zwraca błąd „poza zakresem”. Wynik `read_doc` (jedna strona na wywołanie) mieści się w limicie LargeOutput 2 000 B.

### Typy domenowe (`Credit.Domain`)

- `Fact { Kind, Description, Amount?, Source }`, `Source { DocId, Page, Quote }`, `LoanApplication`, `Recommendation`, `ScoringResult { Amount, Installment, Income, Liabilities, Dti, DtiLimit, WithinPolicy, MaxInstallment, MaxAmount }` (klucze JSON bez zmian, np. `kwota`, `rata`, `wPolityce`).
- `Scoring.Installment`, `Scoring.MaxAmount`, `Scoring.Ltv(amount, propertyValue)` (w pp, do 0,1 pp), `Scoring.Calculate(ScoringInput, CreditPolicy)`; `CreditPolicy` (limity DTI 40%, LTV 80%, limit decyzyjny analityka 300 000 zł, udziały dochodów).
- Wszystkie obliczenia: `decimal`, `MidpointRounding.AwayFromZero`; DTI w punktach procentowych.

### Walidator cytatów

Normalizacja przed porównaniem: białe znaki (w tym tabulatory i końce linii) zwijane do jednej spacji, NBSP/wąskie spacje zamieniane na zwykłe, wielkość liter ignorowana. Zmieniona liczba albo sklejone cyfry (`8240,15`) nie pasują. Cytat nie może zaczynać się ani kończyć w środku liczby: kwota faktu musi występować na stronie jako pełna liczba (cytat „240,15 zł” przy „8 240,15 zł” jest odrzucany). W `Recommendation` liczby scoringu muszą być równe wynikom `credit_score` z tej samej sesji (`ToolCallRecorder`).

### Limit tury i pytania do analityka

`Limity:TuraSekundy` (`LimitOptions.TurnTimeoutSeconds`) liczy pracę agenta i narzędzi — czas oczekiwania na odpowiedź człowieka (`ask_user`) nie jest wliczany (`NoAnalystTimeout`). Po przekroczeniu limitu tura jest przerywana (`AbortAsync`, `TurnStatus.Timeout`). Anulowanie tokenem przekazanym do `EvaluateAsync`/`ContinueAsync`/`AnalyzeAsync` przerywa także oczekujące pytanie do analityka (`IAnalyst.AnswerAsync` dostaje token).

## Rozbieżności względem specyfikacji (3.6–3.9, 3.13)

- Pytania do analityka: natywne `ask_user` zamiast `zapytaj_analityka`.
- `task`, `ask_user` i `skill` muszą być w allow-liście trybu `Empty`.
- Odmowa hooka jest błędem narzędzia po stronie SDK; agent nie traktuje jej jako błędu tury.
- Dane wniosku (kwota, okres, oprocentowanie, data) dostarcza prompt systemowy.
- Dochód z działalności w `credit_score` wymaga decyzji analityka (odpowiedź `ask_user` albo `decyzje-analityka.json`); udział inny niż odpowiedź analityka jest odrzucany.
- `zrodloFaktu` w `credit_score` ma format `D2:1` (dokument:strona) albo `BIK`.
- `Validators.QuoteOnPage` przyjmuje `applicationId` i selektor źródeł.

## Testy

```powershell
dotnet test tests\Credit.Agent.Tests --filter "Category!=Integracja"   # jednostkowe, bez modelu
dotnet test tests\Credit.Agent.Tests --filter "Category=Integracja"    # scenariusze 3.10 na prawdziwym modelu (kilka minut)
```
