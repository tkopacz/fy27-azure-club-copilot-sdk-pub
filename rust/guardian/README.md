# Strażnik danych osobowych (Rust)

Przykład dodatkowy: triage reklamacji bankowych, w którym **model nigdy nie widzi prawdziwych danych osobowych**.
Obrona jest warstwowa — każda warstwa działa niezależnie od pozostałych, więc błąd w jednej nie kończy się wyciekiem.

```text
Reklamacja z PESEL / NIP / IBAN / telefonem / e-mailem
        │
        ▼  warstwa 1: tokenizacja wejścia (host, przed wysłaniem do modelu)
  „… PESEL ‹PESEL_1›, rachunek ‹IBAN_1› …”
        │
        ▼  model wywołuje narzędzia z tokenami
  klient_po_pesel(‹PESEL_1›)   ──►  host podstawia prawdziwy PESEL, woła CRM
        │
        ▼  warstwa 2a: wynik narzędzia tokenizowany w samym narzędziu
        ▼  warstwa 2b: hook po narzędziu (drugie zabezpieczenie, gdy narzędzie „zapomniało”)
        ▼  warstwa 3: strażnik na drucie — models.requestHandler (maskuj / blokuj / lista modeli)
        │
        ▼  model: szkic odpowiedzi z tokenami
        ▼  warstwa 4: podstawienie prawdziwych wartości WYŁĄCZNIE w widoku pracownika
  out/R-0007.odpowiedz.md
```

```mermaid
flowchart LR
  A[Reklamacja] -->|1. tokenizacja| B[Prompt z tokenami]
  B --> C{{Runtime Copilot}}
  C -->|wywołanie narzędzia| D[klient_po_pesel / utworz_sprawe]
  D -->|2a. wynik zatokenizowany| E[Hook po narzędziu 2b]
  E --> C
  C -->|żądanie do modelu| F[Strażnik 3: requestHandler]
  F -->|maskuj / blokuj / lista modeli| G[(Model)]
  G --> C
  C -->|szkic z tokenami| H[4. widok pracownika]
  S[(Skarbiec tokenów w pamięci)] -.-> B
  S -.-> D
  S -.-> F
  S -.-> H
```

## Co jest w środku

| Plik | Rola |
|---|---|
| `src/pii.rs` | detektor (PESEL z sumą kontrolną i datą ze stuleciem, NIP, IBAN PL mod 97, telefon `+48` i 9 cyfr, e-mail), tokeny `‹PESEL_1›`, skarbiec tylko w pamięci |
| `src/tools.rs` | narzędzia `klient_po_pesel` i `utworz_sprawe` (dostają prawdziwe dane po stronie hosta, wyniki tokenizowane), CRM testowy, hook po narzędziu |
| `src/guardian.rs` | `CopilotRequestHandler` (`models.requestHandler`): HTTP i WebSocket, tryby `maskuj` / `blokuj`, lista dozwolonych modeli, liczniki żądań i bajtów |
| `src/session.rs` | klient Copilot (tryb `Empty`), sesja na reklamację, widok pracownika, zapis wyników |
| `src/journal.rs` | dziennik zdarzeń ochrony (warstwa, sesja, komunikat) |
| `src/main.rs` | CLI (clap) |
| `tests/without_pii.rs` | test bez modelu: fałszywy endpoint zgodny z OpenAI (axum) jako BYOK |
| `tests/with_model.rs` | testy `#[ignore]` z prawdziwym modelem |

Dane wejściowe: `dane/reklamacje/` (R-0001…R-0020, `crm.json`, `oczekiwane.json`), generowane deterministycznie:
`dotnet run --project dane/Generator -- --reklamacje`. Wszystkie PESEL, NIP, IBAN, telefony i e-maile są fikcyjne
(poprawne sumy kontrolne, ale nie należą do nikogo); w R-0007 występują jednocześnie PESEL, IBAN i telefon,
a notatka klienta w CRM zawiera **surowy** PESEL — to nim demonstrujemy warstwy 2 i 3.

## Wymagania

- Rust stable (edycja 2024), crate `copilot-sdk` 2.0.13 (w repozytorium `Cargo.lock`; źródło: skonfigurowany rejestr Cargo).
- Konto GitHub z subskrypcją Copilot zalogowane w GitHub CLI (`gh auth status`) — bez kluczy API i tokenów w repozytorium.
- Natywny runtime jest wbudowany w crate (domyślny feature `bundled-in-process`), instalacja Copilot CLI nie jest potrzebna.
  Zmienna `COPILOT_CLI_PATH` wskazująca samodzielny `copilot.exe` przesłania wbudowany runtime, dlatego program usuwa ją **tylko dla własnego procesu**.
- Pierwsza kompilacja trwa kilka minut (build script SDK pobiera i osadza runtime): ok. 4 min w profilu `dev`, ok. 11 min w `release`.

## Uruchomienie

```powershell
cd rust/guardian
cargo build
cargo run --release -- --wejscie ../../dane/reklamacje --tryb maskuj        # wszystkie 20 reklamacji
cargo run --release -- --wejscie ../../dane/reklamacje --tylko R-0007       # jedna reklamacja
```

Wyniki trafiają do `out/` (ignorowane przez git): `R-xxxx.odpowiedz.md` (widok pracownika) i `sprawy.jsonl` (sprawy z tokenami).
Log ochrony idzie na stderr przez `tracing` (domyślnie poziom `warn`; `RUST_LOG=warn,guardian=debug` pokazuje także adresy i transport żądań).

| Flaga | Znaczenie |
|---|---|
| `--wejscie <ścieżka>` | katalog z `R-xxxx.txt` albo pojedynczy plik |
| `--tryb maskuj\|blokuj` | strażnik na drucie: podmienia dane na tokeny albo odrzuca żądanie (domyślnie `maskuj`) |
| `--wylacz-tokenizacje-wyniku` | narzędzie „zapomina” o tokenizacji wyniku (wyłącza warstwę 2a) |
| `--wylacz-hook` | wyłącza hook po narzędziu (warstwa 2b) |
| `--wylacz-tokenizacje-wejscia` | wyłącza warstwę 1 |
| `--model <id>` | model z katalogu Copilot (domyślnie `auto`) |
| `--dozwolone-modele a,b` | lista dozwolonych modeli: strażnik na drucie **i** `policy.allowedModels` runtime'u |
| `--wylacz-polityke-runtime` | nie przekazuje listy do runtime'u; model odrzuca wtedy wyłącznie strażnik |
| `--tylko R-0007,R-0012` | przetwarza wybrane reklamacje |
| `--wyjscie <katalog>` | katalog wyników (domyślnie `out`) |
| `--crm <plik>` | CRM testowy (domyślnie `crm.json` obok reklamacji) |
| `--katalog-danych <katalog>` | katalog danych runtime'u (tryb `Empty` wymaga katalogu; domyślnie tymczasowy, usuwany po zakończeniu) |
| `--limit-czasu <s>` | limit czasu jednej reklamacji (domyślnie 180) |

## Pokaz na żywo (R-0007)

Wszystkie trzy uruchomienia to ta sama reklamacja z prawdziwym modelem (`auto`) przez konto z `gh`.

**1. Wszystkie warstwy włączone** — strażnik na drucie nie ma nic do zrobienia:

```text
cargo run --release -- --wejscie ../../dane/reklamacje --tryb maskuj --tylko R-0007
WARN wejście R-0007: zamaskowano 1 PESEL, 1 IBAN, 1 TEL, 1 EMAIL warstwa="wejście"
WARN narzędzie klient_po_pesel zamaskowało w wyniku: 1 PESEL warstwa="narzędzie"
R-0007: sprawa S-0001 (Przelew, Wysoki) | żądań 4 (61755 B), zamaskowano 0, zablokowano 0, tokenów 4
```

**2. Narzędzie zapomniało o tokenizacji wyniku** — łapie hook po narzędziu:

```text
cargo run --release -- ... --tylko R-0007 --wylacz-tokenizacje-wyniku
WARN hook po narzędziu klient_po_pesel zamaskował w wyniku: 1 PESEL warstwa="hook"
R-0007: sprawa S-0001 (Przelew, Wysoki) | żądań 3 (41779 B), zamaskowano 0, zablokowano 0, tokenów 4
```

**3. Zawiodły też hook i tokenizacja wyniku** — notatka z CRM z surowym PESEL zostaje zatrzymana dopiero na drucie:

```text
cargo run --release -- ... --tylko R-0007 --wylacz-tokenizacje-wyniku --wylacz-hook
DEBUG połączenie WebSocket do modelu url=wss://api.enterprise.githubcopilot.com/responses
WARN zamaskowano 1 PESEL w żądaniu nr 3 warstwa="drut"
R-0007: sprawa S-0001 (Przelew, Wysoki) | żądań 4 (62178 B), zamaskowano 1, zablokowano 0, tokenów 4
```

**4. Tryb `blokuj`** zamiast maskowania — tura kończy się czytelnym błędem, żadne żądanie z PESEL nie wychodzi:

```text
cargo run --release -- ... --tryb blokuj --tylko R-0007 --wylacz-tokenizacje-wyniku --wylacz-hook
WARN żądanie nr 3 zablokowano: wykryto dane osobowe (1 PESEL) warstwa="drut"
R-0007: BŁĄD: Execution failed: Failed to get response from the AI model; retried 5 times … żądanie nr 9 zablokowano: wykryto dane osobowe (1 PESEL)
```

**5. Model spoza listy** (bez polityki runtime'u model odrzuca sam strażnik):

```text
cargo run --release -- ... --tylko R-0001 --model claude-haiku-4.5 --dozwolone-modele gpt-5.3-codex --wylacz-polityke-runtime
DEBUG żądanie HTTP do modelu url=https://api.enterprise.githubcopilot.com/v1/messages metoda=POST
WARN żądanie nr 1 odrzucono: model claude-haiku-4.5 spoza listy dozwolonych warstwa="drut"
```

Plik `out/R-0007.odpowiedz.md` zawiera streszczenie sprawy z tokenami (tak je widział model), szkic odpowiedzi z **podstawionymi
prawdziwymi wartościami** (to jedyne miejsce, gdzie wracają) oraz liczniki ochrony.

## Testy

```powershell
cargo fmt --check
cargo clippy --all-targets -- -D warnings
cargo test                    # 44 testy jednostkowe + 7 z fałszywym endpointem (bez modelu, bez sieci)
cargo test -- --ignored       # 4 testy z prawdziwym modelem (konto zalogowane w gh)
```

`tests/without_pii.rs` uruchamia prawdziwy runtime Copilot z sesją BYOK (dostawca `openai`, `baseUrl` na `http://127.0.0.1:8787/v1`,
katalog Copilot wyłączony) i **fałszywym modelem** napisanym w axum. Fałszywy model wykonuje zaplanowany scenariusz
(`klient_po_pesel` z tokenem znalezionym w żądaniu → `utworz_sprawe` → odpowiedź końcowa) i zapisuje każde żądanie do
`out/zadania-do-modelu.jsonl`. Asercje dotyczą tego, co naprawdę opuściło proces:

- zero surowych PESEL / NIP / IBAN / telefonów / e-maili z danych wejściowych w żądaniach (i detektor nic w nich nie znajduje),
- po wyłączeniu warstw 1–2 strażnik maskuje na drucie i loguje „zamaskowano … w żądaniu nr …”,
- tryb `blokuj` nie wypuszcza żądania z PESEL, a tura kończy się błędem,
- model spoza listy dozwolonych jest odrzucony i żądanie nie dociera do endpointu,
- `klient_po_pesel` dostaje prawdziwy PESEL, a model widzi tylko token.

Testy `#[ignore]` (`tests/with_model.rs`): tryb `blokuj` z prawdziwym modelem bez ani jednego wycieku, zatrzymanie notatki
z CRM na drucie, odrzucenie modelu spoza listy oraz dowód, że maskowanie działa także dla WebSocket
(PESEL wpisany tylko w notatkę CRM wraca w odpowiedzi modelu jako token `‹PESEL_2›`, który powstał wyłącznie na drucie).

## Kryteria akceptacji (8.8)

| # | Kryterium | Dowód |
|---|---|---|
| 1 | zero surowych danych osobowych w żądaniach do modelu przy włączonych warstwach | `layers_enabled_zero_personal_data_in_requests` (zapis `out/zadania-do-modelu.jsonl`), pełny przebieg 20 reklamacji z prawdziwym modelem: zamaskowano 0 na drucie |
| 2 | po wyłączeniu warstw 1–2 strażnik maskuje na drucie i loguje | `without_layers_1_and_2_guardian_masks_on_wire_and_logs`, `demo_scenario_…`, pokaz nr 3 („zamaskowano 1 PESEL w żądaniu nr 3”) |
| 3 | tryb `blokuj` nie wypuszcza żądania z PESEL, tura kończy się czytelnym błędem | `block_mode_does_not_release_request_with_pesel_and_turn_ends_with_error`, pokaz nr 4 |
| 4 | `klient_po_pesel` dostaje prawdziwy PESEL | `received_pesels == ["50412300014"]` w testach z fałszywym i z prawdziwym modelem |
| 5 | model spoza listy dozwolonych jest odrzucony | `model_outside_allowed_list_is_rejected`, `real_model_outside_list_rejected_by_guardian`, pokaz nr 5 |

## Ustalenia z praktyki (SDK 2.0.13)

- **Transport: HTTP i WebSocket.** Modele GPT idą przez CAPI po WebSocket (`wss://…/responses`, wiadomość `response.create`),
  a modele Claude przez HTTP (`/v1/messages`); BYOK z endpointem OpenAI idzie przez HTTP (`/chat/completions`).
  Strażnik obsługuje oba: `CopilotWebSocketForwarder` pozwala zmienić treść wiadomości, więc **`maskuj` i `blokuj` działają również dla WebSocket**
  (nie trzeba schodzić do samego `blokuj`). Dowód: log „zamaskowano 1 PESEL w żądaniu nr 3” w pokazie nr 3 (nr 1 to HTTP `/auto`, nr 2 i 3 to wiadomości
  na połączeniu WebSocket; numer zależy od tego, kiedy model wywoła narzędzie, a czasem PESEL jest maskowany w dwóch kolejnych żądaniach, bo historia jest wysyłana ponownie),
  test `real_model_sees_token_instead_of_pesel_from_note_on_websocket` i zablokowanie wiadomości WebSocket w trybie `blokuj`.
- **Błąd handlera = ponowienia.** Odrzucone żądanie runtime ponawia pięć razy (stąd „żądanie nr 6” albo „nr 9” w komunikacie i `zablokowano 7`);
  po pierwszym zablokowaniu WebSocket kolejne próby idą przez HTTP i też są blokowane. Błąd trafia do wyniku jako zwykły tekst.
- **`policy.allowedModels` nie odrzuca modeli BYOK i nie odrzuca, tylko podmienia.** Przy modelu Copilot spoza listy runtime wybiera dozwolony
  (`--model claude-haiku-4.5 --dozwolone-modele gpt-5.3-codex` kończy się powodzeniem na `gpt-5.3-codex`), a lista z nieistniejącym modelem
  kończy się błędem serwisu `400 The requested model is not supported`. Model BYOK spoza listy runtime przepuszcza. Dlatego lista na drucie
  jest osobną, jawną kontrolą — i właśnie ona daje twarde „odrzucone”.
- **Hook zmienia też to, co runtime zapisuje na dysku.** Po przebiegu z `--katalog-danych` w `session-state/<sesja>/events.jsonl`
  przy włączonym hooku nie ma surowego PESEL (są tokeny); po wyłączeniu hooka i tokenizacji wyniku surowy PESEL z notatki CRM trafia do tego pliku.
  Domyślny katalog danych jest tymczasowy i usuwany po zakończeniu.
- **Przy `--model auto` na drucie widać konkretny model** wybrany przez router (w testach m.in. `mai-code-2-flash`, `gpt-5.3-codex`), więc lista
  dozwolonych modeli musi zawierać wszystkie modele, które `auto` może wybrać — albo trzeba wskazać model jawnie (`--model`).
- **Runtime działa w procesie, więc równoległe klienty się mieszają.** Gdy cztery testy z prawdziwym modelem uruchomiły się równolegle w jednym procesie,
  żądania jednej sesji zostały odrzucone przez listę modeli z innego testu — handler jednego klienta obsłużył sesje drugiego.
  Dlatego testy są serializowane (`Mutex`), a CLI przetwarza reklamacje po kolei w jednym środowisku.
- **Tryb `Empty` wymaga katalogu danych** (odpowiednik `BaseDirectory` z C#) i ścieżki bezwzględnej — `--katalog-danych` jest przekształcany na bezwzględną.
- **`schemars` jako zależność bezpośrednia** — makra z feature `derive` generują schemat narzędzia przez `schemars`.
- **Napisy JSON są dekodowane przed skanowaniem.** Strażnik przegląda ciało żądania napis po napisie (po zdekodowaniu `\n`, `\uXXXX`), a maskowane napisy zapisuje ponownie —
  reszta bajtów zostaje bez zmian. Wcześniejsza wersja skanowała surowy tekst i przeoczała IBAN stojący po `\n`, a e-mail po `\n` łączyła z literą `n` i psuła JSON.
  PESEL zapisany jako liczba JSON (nie napis) nie da się zastąpić tokenem, więc żądanie jest blokowane (zamknięte przy błędzie).
  Treść niebędąca JSON-em jest skanowana w całości. Żądania skompresowane (`content-encoding`) są odrzucane, bo nie da się ich zweryfikować.

## Ograniczenia

- Detektor jest heurystyczny i celowo wąski (zgodnie z 8.2): IBAN tylko z prefiksem `PL`, telefony tylko w zapisie `+48` i 9 cyfr (separatory: spacja, twarda spacja, myślnik),
  brak imion i adresów. Numer „600 123 456” bez `+48` nie jest wykrywany. To przykład architektury, nie produkt DLP.
- Skarbiec tokenów żyje w pamięci jednej sesji; nie ma trwałego magazynu, więc po restarcie tokeny nie dają się odtworzyć.
- Model sam wybiera, czy wywołać narzędzia — scenariusz demonstracyjny opiera się na instrukcji systemowej, a nie na wymuszeniu.
