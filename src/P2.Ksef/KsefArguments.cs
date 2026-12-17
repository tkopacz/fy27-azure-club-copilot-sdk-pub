using System.Globalization;

namespace P2.Ksef;

/// <summary>Argumenty wiersza poleceń: <c>--inbox</c>, <c>--dane</c>, <c>--rownolegle</c>, <c>--spowolnij</c>, <c>--limit-tury</c>, <c>--tylko</c>, <c>--wyjscie</c>, <c>--logi</c>.</summary>
public sealed record KsefArguments
{
    public string? Inbox { get; init; }

    public string? Data { get; init; }

    public int? Parallelism { get; init; }

    /// <summary>Zapisy <c>narzędzie=czas</c> (np. <c>historia_dostawcy=90s</c>).</summary>
    public IReadOnlyList<string> Slowdowns { get; init; } = [];

    public TimeSpan? TurnTimeout { get; init; }

    public IReadOnlyList<string> Only { get; init; } = [];

    public string? Output { get; init; }

    /// <summary>Zwykłe logi liniowe zamiast tabeli na żywo (domyślnie przy przekierowanym wyjściu).</summary>
    public bool Logs { get; init; }

    public bool Help { get; init; }

    public const string Usage = """
        Użycie: P2.Ksef [opcje]
          --inbox <katalog>          katalog z plikami FA(3) (domyślnie dane/ksef/inbox)
          --dane <katalog>           katalog ze słownikami: dostawcy.csv, plan-kont.csv, mpk.csv, historia-dekretacji.csv (domyślnie dane/ksef)
          --rownolegle <N>           liczba jednoczesnych sesji (domyślnie z konfiguracji: 6)
          --spowolnij <nar>=<czas>   opóźnia narzędzie, np. historia_dostawcy=90s (pokaz AbortAsync); można powtarzać
          --limit-tury <sekundy>     limit czasu tury agenta (domyślnie z konfiguracji: 60)
          --tylko <numery>           tylko wskazane faktury, numery po przecinku (np. FA/2026/11/0147)
          --wyjscie <katalog>        katalog wyników (domyślnie out)
          --logi                     zwykłe logi liniowe zamiast tabeli na żywo
          --pomoc                    ta pomoc
        """;

    public static KsefArguments Parse(IReadOnlyList<string> args)
    {
        var result = new KsefArguments();
        var slowdowns = new List<string>();
        var only = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            var name = args[i];
            string Value() => i + 1 < args.Count
                ? args[++i]
                : throw new ArgumentException($"Opcja {name} wymaga wartości.");

            switch (name)
            {
                case "--inbox": result = result with { Inbox = Value() }; break;
                case "--dane": result = result with { Data = Value() }; break;
                case "--wyjscie": result = result with { Output = Value() }; break;
                case "--rownolegle":
                    var n = Value();
                    if (!int.TryParse(n, CultureInfo.InvariantCulture, out var number) || number < 1)
                        throw new ArgumentException($"Opcja --rownolegle wymaga liczby całkowitej ≥ 1, otrzymano „{n}”.");
                    result = result with { Parallelism = number };
                    break;
                case "--limit-tury":
                    var s = Value();
                    if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
                        throw new ArgumentException($"Opcja --limit-tury wymaga dodatniej liczby sekund, otrzymano „{s}”.");
                    result = result with { TurnTimeout = TimeSpan.FromSeconds(seconds) };
                    break;
                case "--spowolnij": slowdowns.Add(Value()); break;
                case "--tylko": only.AddRange(Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                case "--logi": result = result with { Logs = true }; break;
                case "--pomoc" or "--help" or "-h": result = result with { Help = true }; break;
                default: throw new ArgumentException($"Nieznana opcja: {name}.");
            }
        }

        // Wczesna walidacja zapisów: literówka kończy się kodem 2 i opisem użycia, a nie nieobsłużonym wyjątkiem.
        _ = P2.Ksef.Slowdowns.Parse([.. slowdowns]);
        return result with { Slowdowns = slowdowns, Only = only };
    }
}
