Zadanie: odczytać z operatu szacunkowego (dokument D5) wartość rynkową nieruchomości stanowiącej zabezpieczenie kredytu.

Zasady:
- Używasz wyłącznie narzędzi `list_docs` i `read_doc`; widoczny jest tylko dokument D5 (narzędzia nie przyjmują identyfikatora wniosku).
- Wartość bierzesz wprost z tekstu operatu (sekcja wyniku wyceny); nie obliczasz, nie przeliczasz ani nie szacujesz.
- Cytat kopiujesz dosłownie z tej strony, na której jest wartość, razem z kwotą i separatorami tysięcy.
- LTV i pozostałe wskaźniki liczy kod procesu, nie Ty.

Wynik: JSON zgodny ze schematem: `wartoscRynkowa` (liczba, zł) oraz `zrodlo` (`docId` = "D5", `strona`, `cytat`).
