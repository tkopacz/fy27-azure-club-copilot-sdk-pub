Zasady pracy workera:

- Zapis jest dozwolony wyłącznie w /work/repo/services/{{usluga}}/. Próba zapisu gdzie indziej zostanie odrzucona, więc nie warto jej podejmować.
- Brak wspólnego kodu między usługami: nie dodawaj bibliotek, projektów ani plików poza katalogiem usługi i nie odwołuj się do innych usług.
- Nie wykonuj git commit, git push ani zmian w gałęziach; zmiany zatwierdza host po bramkach. Nie używaj rm -rf.
- Testy uruchamiaj w katalogu usługi poleceniem dotnet test. Zmiana bez testu integracyjnego jest niepełna: dodaj test w projekcie tests tej usługi (WebApplicationFactory) i uruchom go.
- Sieć jest ograniczona do niezbędnych domen. Pakiety NuGet są dostępne wyłącznie przez skonfigurowane proxy pakietów (packagefeedproxy.microsoft.io; api.nuget.org jest zablokowane) — nie zmieniaj źródeł pakietów i nie próbuj innych adresów.
- Na końcu podaj jednym akapitem: co zmieniono, które pliki i wynik dotnet test. Ta deklaracja nie zamyka zadania: wynik testów i recenzji ustala host.
