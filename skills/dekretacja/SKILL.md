---
name: dekretacja
description: Polityka rachunkowości Contoso Sklep sp. z o.o. do dekretacji faktur zakupowych (konto, MPK, uzasadnienie, pewność). Użyj przy każdym zadaniu zaproponowania dekretacji pozycji faktury.
---

# Dekretacja faktur zakupowych — polityka rachunkowości

Zasady obowiązują przy każdej propozycji dekretacji. Fakty (plan kont, MPK, dostawca, historia dekretacji) pobieraj narzędziami `plan_kont`, `mpk`, `dostawca` i `historia_dostawcy`; nie zgaduj numerów kont ani kodów MPK.

## Konta

- Sprzęt o cenie jednostkowej powyżej 10 000 zł netto → środki trwałe `010-04`.
- Sprzęt o cenie jednostkowej do 10 000 zł netto → wyposażenie niskocenne `401-03`.
- Licencje i subskrypcje oprogramowania → `402-03`.
- Usługi IT → `402-01`.
- Transport i usługi kurierskie → `402-04`.
- Szkolenia zewnętrzne → `402-05`.
- Materiały biurowe → `401-02`.
- Pozostałe koszty, których żadna reguła nie obejmuje → `409-02`, ale tylko z pytaniem do księgowej.

Próg 10 000 zł dotyczy ceny jednostkowej netto jednego sprzętu, nie wartości całej pozycji.

## Konta wycofane

Konto oznaczone w planie kont jako nieaktywne jest wycofane. Nie używaj go, nawet jeśli występuje w historii dostawcy. Użyj następcy wskazanego w planie kont (`plan_kont`, pole `nastepca`).

## MPK (miejsce powstawania kosztów)

1. Z opisu pozycji: dział odbiorcy (np. „dla zespołu IT” → `IT`).
2. W drugiej kolejności z historii dostawcy (`historia_dostawcy`): najnowsze dekretacje o podobnym opisie.
3. MPK nieaktywne jest niedozwolone; kody sprawdzaj narzędziem `mpk`.
4. MPK podawaj zawsze, gdy dział wynika z opisu lub z historii, także dla konta, które MPK nie wymaga (np. środek trwały `010-04` dla zespołu IT dostaje MPK `IT`).
5. Gdy konto wymaga MPK, a dział nie wynika ani z opisu, ani z historii: pytanie do księgowej.

## Każda pozycja

- Dokładnie jedna pozycja dekretacji dla każdego wiersza faktury (`nrWiersza` zgodny z `NrWierszaFa`).
- `kwotaNetto` równa wartości netto wiersza (P_11) co do grosza.
- `uzasadnienie`: jedno–dwa zdania, dlaczego to konto i to MPK.
- `zrodla`: `historia:<data>` (data wpisu z historii), `polityka:<reguła>` (np. `polityka:prog-srodkow-trwalych`), `opis` (wniosek z opisu pozycji).

## Pewność i pytania do księgowej

- `pewnosc` to liczba od 0 do 1 dla całej faktury.
- Pewność poniżej 0,9 albo brak informacji (nieznany dostawca bez historii, niejednoznaczny opis, np. „usługa wg umowy”) → dodaj pytanie do księgowej w `pytaniaDoKsiegowej` zamiast zgadywać.
- Gdy wszystko jest jasne, `pytaniaDoKsiegowej` jest pustą listą.

## Czego nie robić

- Nie poprawiaj ani nie przeliczaj kwot na fakturze; niezgodności sum zgłasza kod, nie agent.
- Nie wymyślaj kont ani MPK spoza planu kont i listy MPK.
