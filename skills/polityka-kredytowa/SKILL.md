---
name: polityka-kredytowa
description: Polityka kredytowa Contoso Bank dla kredytów hipotecznych — dochody, zobowiązania, DTI, zgody, kody pytań do analityka i forma rekomendacji.
---
# Polityka kredytowa (bank przykładowy)

Dane są syntetyczne; wszystkie liczby (rata, dochód, zobowiązania, DTI, maksymalna rata i kwota) liczy wyłącznie narzędzie `credit_score`.

## Dochody
- Umowa o pracę: średnia netto z 3 miesięcy z zaświadczenia pracodawcy (`rodzaj`: `umowa_o_prace`, `udzial` 1).
- Działalność gospodarcza: 70% średniego miesięcznego przychodu (`rodzaj`: `dzialalnosc`; 70% dolicza kod, model przekazuje przychód z cytatu).
- Działalność krótsza niż 12 miesięcy: 50% tej kwoty wyłącznie za zgodą analityka; przed scoringiem zadać pytanie analitykowi (`udzial` 0,5 przy „uwzględnić 50%”, 0 przy „nie uwzględniać”).

## Zobowiązania
- Raty kredytów i leasingów: kwota raty z dokumentu albo z BIK (`rata_kredytu`, `rata_leasingu`; pozycja BIK „kredyt_ratalny” to `rata_kredytu`).
- Karta kredytowa: 3% limitu miesięcznie (`karta_kredytowa`; model przekazuje limit, obciążenie liczy kod).

## Wskaźniki
- DTI: limit 40%. Wszystkie wartości wyłącznie z narzędzia `credit_score`.
- Kwota alternatywna: osobne wywołanie `credit_score` (wielokrotność 10 000 zł nie większa niż `maksKwota`).

## Zgody
- BIK wyłącznie po zarejestrowaniu zgody klienta; przy odmowie poinformować analityka i nie ponawiać.

## Rodzaje faktów
- `dochod_umowa_o_prace` — średnie wynagrodzenie netto z zaświadczenia (kwota z cytatu).
- `przychod_dzialalnosc` — średni miesięczny przychód z działalności (kwota z cytatu).
- `data_rozpoczecia_dzialalnosci` — data z CEIDG (bez kwoty).
- `rata_leasingu` — miesięczna rata leasingu.
- `rata_kredytu` — miesięczna rata kredytu.
- `limit_karty_kredytowej` — limit karty kredytowej.

## Kody pytań otwartych
W trybie procesowym (bez konsoli) pytanie do analityka to kod z poniższej listy; odpowiedź dobiera proces z decyzji zapisanych dla wniosku.
- `DZIALALNOSC_PONIZEJ_12M` — Działalność gospodarcza trwa krócej niż 12 miesięcy: czy uwzględnić 50% dochodu z działalności? Opcje: „uwzględnić 50%”, „nie uwzględniać”.
- `BRAK_DOKUMENTU_DOCHODU` — Brak dokumentu potwierdzającego deklarowany dochód. Opcje: „uzupełnić dokumenty”, „pominąć dochód”.
- `NIEZGODNOSC_DOKUMENTOW` — Kwoty w dokumentach są ze sobą niezgodne. Opcje: „wyjaśnić z klientem”, „przyjąć niższą kwotę”.

## Rekomendacja
- Fakty z cytatem i stroną; niezgodności z polityką; pytania i decyzje analityka; propozycja; decyzja należy do analityka.
