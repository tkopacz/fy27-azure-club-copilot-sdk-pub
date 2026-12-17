# Scenariusze pokazów — Azure Club 17.12.2026

Pokazy odpowiadają slajdom prezentacji v5. Każdy przykład ma własny `README.md` ze szczegółami; tu — kolejność kroków, to, co ma być widać, i plan awaryjny.

## 0. Przygotowanie środowiska (przed sesją)

```powershell
gh auth status                                              # aktywne konto z subskrypcją Copilot
dotnet build AzureClub.Examples.slnx
dotnet run --project src/P0.Start                           # test środowiska: tryb Empty, runtime w procesie, jedno narzędzie
dotnet run --project dane/Generator -- --wszystko           # deterministyczne dane (ziarno 20261217)
podman machine start                                        # jeśli używasz Podmana
podman run --rm -d -p 18888:18888 -p 4317:18889 -p 4318:18890 `
  -e DASHBOARD__FRONTEND__AUTHMODE=Unsecured -e DASHBOARD__OTLP__AUTHMODE=Unsecured `
  --name aspire-dashboard mcr.microsoft.com/dotnet/aspire-dashboard:latest   # http://localhost:18888
podman run -d --name azurite-p3 -p 10000:10000 mcr.microsoft.com/azure-storage/azurite `
  azurite-blob --blobHost 0.0.0.0 --skipApiVersionCheck --loose               # przykład 3
podman run -d --name dtsemulator -p 8080:8080 -p 8082:8082 mcr.microsoft.com/dts/dts-emulator:latest   # przykład 5
```

Przykład 4: sieć `fabryka-net`, proxy i obraz `contoso/copilot-worker` — `infra\p4\prepare-network.ps1` (to samo robi koordynator przy pierwszym uruchomieniu).
VS Code z oknem Agents (Add Remote Agent Host) — pokaz 3 (niezweryfikowane; sprawdzona droga zapasowa: klient `scripts/ahp-client`).
Nagranie zapasowe wariantu chmurowego przykładu 4 (wariant chmurowy nie był uruchamiany w pełni — tworzy PR-y).

## 1. Pokaz 1 — wniosek kredytowy (część 3, po slajdzie „Wniosek kredytowy: agent uzasadnia, kod liczy”)

1. `dotnet run --project src/P1.Credit -- W-2026-0412`.
2. Agent zbiera fakty z dokumentów (persona `dokumenty`), pyta analityka o dochód z krótkiej działalności → „uwzględnić 50%”.
3. `bik_report` zostaje odrzucony przez hook (brak zgody) — rekomendacja tury 1 zawiera pytanie o zgodę.
4. Analityk: `zgoda W-2026-0412`; „Zgoda na BIK zarejestrowana; uzupełnić ocenę.” → DTI 51,4% (> 40%), kwota alternatywna 250 000 zł → DTI 39,5%.
5. Rekomendacja z cytatami i stronami, walidator, „Decyzja: analityk”. Wyniki: `out/W-2026-0412/`.

Co podkreślić: agent zbiera i uzasadnia, **kod liczy**, analityk decyduje. Awaryjnie: `out/W-2026-0412/rekomendacja.json` i `audyt.jsonl` z poprzedniego przebiegu.

## 2. Pokaz 2 — faktury z KSeF (część 3, po slajdzie „Faktury z KSeF: tysiące krótkich sesji”)

1. `dotnet run --project src/P2.Ksef -- --inbox dane/ksef/inbox --rownolegle 6`.
2. Tabela na żywo: 27 faktur regułą, 1 w EUR do kolejki, 12 do agenta (6 równolegle).
3. FA/2026/11/0147 → `010-04 · 402-03 · 402-05`, MPK IT; FA/2026/11/0152 → poprawka z konta wycofanego na `402-01`.
4. `--spowolnij historia_dostawcy=90s --limit-tury 8 --tylko FA/2026/11/0160` → `AbortAsync`, faktura w kolejce. Aspire Dashboard: ślad faktury z narzędziami.

## 3. Pokaz 3 — sesja, która przeżywa proces (część 4, po slajdzie „AHP na drucie: kanały i akcje”)

1. Azurite; w `src\P3.Tickets` (po `dotnet build`): instancja A `dotnet bin\Debug\net10.0\P3.Tickets.dll --port 5001`,
   instancja B `... --port 5002 --ahp` (tokeny AHP wypisuje raz na stderr). Strona: `http://localhost:5001/zaloguj?u=anna`.
2. Anna: „Paczka z zamówienia 4711 przyszła uszkodzona.” → `lookup_order`, `kb_search`, zgoda w przeglądarce → `create_return` → RMA-0412.
3. Zatrzymanie instancji A (`Stop-Process -Force`), przeglądarka przechodzi na `:5002`, „Na czym skończyliśmy?” — historia z `sessionFs`.
4. Piotr otwiera sesję Anny → 403, brak wywołań runtime.
5. VS Code → Agents → „Add Remote Agent Host” → `ws://localhost:7400` + token (niezweryfikowane). Sprawdzona droga:
   `node scripts/ahp-client/ahp-client.mjs ws://localhost:7400 <TokenPolaczenia> <TokenAhp> utworz konsultant-l2-001 "…"` →
   notatka konsultanta pojawia się w przeglądarce Anny.

Cały scenariusz automatycznie (z weryfikacją kryteriów): `.\scripts\demo-p3.ps1`.

## 4. Pokaz 4 — fabryka poprawek (część 4, po slajdzie „Sandbox z kodu: polityka i sesja w chmurze”)

1. `dotnet run --project src/P4.Factory -- naglowki --backend kontener` (albo `--backend chmura --repo wlasciciel/nazwa` — tworzy PR-y w tym repozytorium).
2. Koordynator planuje cztery zadania, `start_worker` × 4, sonda sieci (example.com i api.nuget.org zablokowane, obowiązkowe proxy pakietów `packagefeedproxy.microsoft.io` → 200).
3. Widok na żywo: stany i zdarzenia workerów; bramki `run_gate(testy)` i `run_gate(recenzja)` wykonuje host.
4. Podsumowanie: usługa, testy, werdykt recenzenta, łatka; scalenie po akceptacji człowieka.

## 5. Pokaz dodatkowy — strażnik danych w Rust (część 4, po slajdzie „Inne mechanizmy: koszt, ruch, telemetria, jakość”)

```powershell
cd rust/guardian
cargo run --release -- --wejscie ../../dane/reklamacje --tryb maskuj --tylko R-0007
cargo run --release -- --wejscie ../../dane/reklamacje --tylko R-0007 --wylacz-tokenizacje-wyniku --wylacz-hook   # łapie strażnik na drucie
cargo run --release -- --wejscie ../../dane/reklamacje --tryb blokuj --tylko R-0007 --wylacz-tokenizacje-wyniku --wylacz-hook
cargo test
```

## 6. Pokaz 5 — kredyt od wniosku do umowy (część 5, po slajdzie „MAF + Copilot: GitHubCopilotAgent”)

1. Emulator DTS i Aspire Dashboard; `dotnet run --project src/P5.CreditProcess -- start W-2026-0412`.
2. Fan-out: analiza dokumentów, operat, BIK równolegle; scoring: DTI 51,4% → komitet (skrzynka decyzji `http://localhost:5300/skrzynka`).
3. `kill -9` workera i restart `dotnet run --project src/P5.CreditProcess -- worker W-2026-0412`: workflow wznawia się, bez ponownej analizy (`sesje.jsonl`).
4. Komitet: „tak, 250 000 zł” → scoring ponownie (DTI 39,5%, LTV 44,6%) → projekt umowy → akceptacja → wysyłka (`out/p5/W-2026-0412/`).
5. Aspire Dashboard: workflow i tury Copilot w jednym śladzie.
