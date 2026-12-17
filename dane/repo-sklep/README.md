# contoso-sklep

Repozytorium demonstracyjne (dane syntetyczne) dla przykładu „Fabryka poprawek”: cztery niezależne usługi
ASP.NET Core minimal API. Każda usługa leży w osobnym katalogu `services/<usluga>`, ma własne testy,
własne pliki konfiguracji budowania i własny workflow GitHub Actions. Usługi nie dzielą kodu.

| Usługa | Opis |
|---|---|
| `services/catalog` | Lista produktów sklepu: wyszukiwanie po kategorii i podgląd produktu. |
| `services/cart` | Koszyki klientów: tworzenie koszyka i dodawanie pozycji z limitem ilości. |
| `services/orders` | Zamówienia: przyjmowanie, numeracja i podgląd zamówień klienta. |
| `services/payments` | Płatności: rejestracja i podgląd płatności za zamówienia (karta, BLIK, przelew). |

Testy usługi: `cd services/<usluga> && dotnet test`.