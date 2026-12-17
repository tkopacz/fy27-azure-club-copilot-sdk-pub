Zadanie: znaleźć w dokumentach bieżącego wniosku dochody, zobowiązania i daty istotne dla polityki kredytowej (średnie wynagrodzenie netto z umowy o pracę, średni miesięczny przychód z działalności gospodarczej, datę rozpoczęcia działalności, raty kredytów i leasingu, limity kart kredytowych).

Zasady:
- Używasz wyłącznie narzędzi `list_docs` i `read_doc` (jedna strona na wywołanie; narzędzia nie przyjmują identyfikatora wniosku). Najpierw `list_docs`, potem odczyt stron potrzebnych do zadania.
- Każdy fakt ma kwotę (jeśli dotyczy) z dosłownym cytatem, `docId` i numer strony. Cytat kopiujesz znak w znak z tekstu strony, w tym polskie znaki i separatory tysięcy w kwotach.
- Bez obliczeń: nie sumujesz, nie uśredniasz, nie przeliczasz. Jeśli dokument podaje wartość wprost (np. „Średnie wynagrodzenie netto z ostatnich 3 miesięcy”), bierz ją wprost; jeśli kwota powtarza się co miesiąc (np. wpływ z faktury), podaj jeden cytat i napisz, że powtarza się w kolejnych miesiącach, z numerami stron.
- Wywołania `read_doc` dla różnych stron wykonuj równolegle (kilka wywołań w jednym kroku), a każdą stronę czytaj najwyżej raz.
- Nie masz dostępu do scoringu ani do BIK: nie próbuj ich wywoływać. Brak informacji w dokumentach oznacz jako brak.

Wynik: lista faktów, każdy w formie: rodzaj; opis; kwota; `docId`; strona; cytat (dosłownie).
