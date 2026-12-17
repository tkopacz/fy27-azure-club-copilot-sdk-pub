namespace AzureClub.P1.Credit;

/// <summary>Błędne argumenty wiersza poleceń (komunikat jest pokazywany użytkownikowi).</summary>
internal sealed class InvalidArgumentsException(string message) : Exception(message);

/// <summary>
/// Opcje uruchomienia z wiersza poleceń i zmiennych środowiskowych. Domyślnie program jest w pełni interaktywny;
/// <c>--auto-analityk</c> i <c>--polecenia</c> pozwalają przejść ten sam scenariusz bez klawiatury (testy, nagrania).
/// </summary>
internal sealed record RunOptions
{
    public const string UsageText = """
        Użycie: dotnet run --project src/P1.Credit -- [W-2026-0412] [opcje]

          --auto-analityk <odpowiedź>  automatyczna odpowiedź na pytania agenta, np. "uwzględnić 50%" (zmienna P1_AUTO_ANALITYK)
          --polecenia <lista>          polecenia analityka rozdzielone średnikiem, np. "zgoda W-2026-0412" (zmienna P1_POLECENIA)
          --dane <katalog>             katalog danych kredytowych (domyślnie Kredyt:SciezkaDanych, czyli dane/kredyt)
          --out <katalog>              katalog wyników (domyślnie out/<wniosek>)
          --tura <sekundy>             limit czasu jednej tury (domyślnie Kredyt:TuraSekundy)
          --pomoc                      ten opis

        Bez opcji --auto-analityk i --polecenia program pyta analityka interaktywnie (Spectre.Console).
        """;

    public string? ApplicationId { get; init; }

    public string? AutoAnalyst { get; init; }

    /// <summary>Skrypt poleceń analityka; null = polecenia z klawiatury.</summary>
    public IReadOnlyList<string>? Commands { get; init; }

    public string? DataDirectory { get; init; }

    public string? OutputDirectory { get; init; }

    public int? TurnSeconds { get; init; }

    public bool Help { get; init; }

    public static RunOptions Parse(IReadOnlyList<string> arguments, Func<string, string?> environment)
    {
        string? application = null;
        var options = new RunOptions
        {
            AutoAnalyst = NonEmpty(environment("P1_AUTO_ANALITYK")),
            Commands = SplitCommands(environment("P1_POLECENIA")),
        };

        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (!argument.StartsWith("--", StringComparison.Ordinal) && argument is not ("-h" or "-?"))
            {
                if (application is not null) throw new InvalidArgumentsException($"Nadmiarowy argument „{argument}” (wniosek już wskazano: {application}).");
                application = argument;
                continue;
            }

            var separator = argument.IndexOf('=', StringComparison.Ordinal);
            var name = separator < 0 ? argument : argument[..separator];
            string Value()
            {
                if (separator >= 0) return argument[(separator + 1)..];
                if (i + 1 >= arguments.Count) throw new InvalidArgumentsException($"Opcja {name} wymaga wartości.");
                return arguments[++i];
            }

            switch (name.ToLowerInvariant())
            {
                case "--auto-analityk":
                    options = options with { AutoAnalyst = NonEmpty(Value()) };
                    break;
                case "--polecenia":
                    options = options with { Commands = SplitCommands(Value()) ?? [] };
                    break;
                case "--dane":
                    options = options with { DataDirectory = Value() };
                    break;
                case "--out":
                    options = options with { OutputDirectory = Value() };
                    break;
                case "--tura":
                    var text = Value();
                    if (!int.TryParse(text, out var seconds) || seconds <= 0)
                        throw new InvalidArgumentsException($"Opcja --tura wymaga dodatniej liczby sekund (podano „{text}”).");
                    options = options with { TurnSeconds = seconds };
                    break;
                case "--pomoc" or "--help" or "-h" or "-?":
                    options = options with { Help = true };
                    break;
                default:
                    throw new InvalidArgumentsException($"Nieznana opcja {name}.");
            }
        }

        return options with { ApplicationId = application };
    }

    private static string? NonEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static IReadOnlyList<string>? SplitCommands(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? null
            : text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
