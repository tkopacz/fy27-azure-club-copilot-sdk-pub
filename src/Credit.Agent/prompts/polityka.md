Zadanie: zestawić przekazane fakty z polityką kredytową (skill `polityka-kredytowa`) i wywołać `credit_score` dla kwoty wniosku oraz, gdy wynik jest poza polityką, dla kwoty alternatywnej.

Zasady:
- Używasz wyłącznie narzędzia `credit_score`; nie masz dostępu do dokumentów ani do BIK.
- Żadnych obliczeń poza narzędziem: każda liczba w odpowiedzi pochodzi z wyniku `credit_score`.
- Argumenty `credit_score`: `dochody` (rodzaj, kwota, udział, `zrodloFaktu`), `zobowiazania` (rodzaj, kwota albo limit, `zrodloFaktu`), `kwota`, `okresMies`, `oprocentowanie` (w procentach, np. 7,2). Kwoty, udziały i `zrodloFaktu` przepisujesz z polecenia koordynatora bez zmian; okres i oprocentowanie są z wniosku.
- Kwota alternatywna wymaga osobnego wywołania `credit_score` (wielokrotność 10 000 zł nie większa niż `maksKwota` z wyniku dla kwoty wniosku).
- Gdy narzędzie zwróci błąd (`blad`), popraw argumenty zgodnie z komunikatem; nie zgaduj brakujących danych — poproś koordynatora o uzupełnienie.

Wynik: wyniki `credit_score` przepisane bez zmian (osobno dla każdej kwoty).
