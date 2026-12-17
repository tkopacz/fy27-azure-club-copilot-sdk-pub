namespace AzureClub.P4.Factory;

/// <summary>Argumenty wiersza poleceń: <c>naglowki|&lt;własne&gt; [--backend kontener|chmura] [opcje]</c> albo <c>sprzatnij</c>.</summary>
public sealed record FactoryArguments(
    string Command,
    string Backend,
    string? Repo,
    string? Branch,
    IReadOnlyList<string>? Services,
    string? Order,
    bool NoLiveView,
    int? TimeLimitMinutes,
    bool Help)
{
    public const string DemoCommand = "naglowki";

    public const string CleanupCommand = "sprzatnij";

    /// <summary>Zlecenie z pokazu (examples.md, 6.3).</summary>
    public const string HeadersOrder =
        "W każdej usłudze dodać middleware ustawiający nagłówki Content-Security-Policy, Strict-Transport-Security i X-Content-Type-Options " +
        "oraz test integracyjny sprawdzający nagłówki. Bez wspólnego kodu między usługami.";

    public static readonly string Usage = """
        Użycie:
          dotnet run --project src/P4.Factory -- naglowki [--backend kontener|chmura] [opcje]
          dotnet run --project src/P4.Factory -- <nazwa> --zlecenie "treść zlecenia" [opcje]
          dotnet run --project src/P4.Factory -- sprzatnij

        Opcje:
          --backend kontener|chmura   gdzie pracują workerzy (domyślnie: kontener)
          --uslugi a,b                ogranicza listę usług (domyślnie: catalog,cart,orders,payments)
          --repo wlasciciel/nazwa     repozytorium dla backendu chmurowego (też: Fabryka:RepozytoriumChmury)
          --galaz main                gałąź bazowa backendu chmurowego
          --zlecenie "..."            własne zlecenie zamiast zlecenia z pokazu
          --limit-minut N             twardy limit całego przebiegu (domyślnie: 60)
          --bez-widoku                log liniowy zamiast widoku na żywo
          sprzatnij                   usuwa kontenery workerów, proxy i sieć fabryka-net
        """;

    public string OrderText =>
        !string.IsNullOrWhiteSpace(Order) ? Order.Trim()
        : Command == DemoCommand ? HeadersOrder
        : throw new FormatException($"polecenie „{Command}” wymaga opcji --zlecenie \"treść zlecenia\"");

    public static FactoryArguments Parse(string[] args)
    {
        string? command = null;
        var backend = "kontener";
        string? repo = null, branch = null, order = null;
        IReadOnlyList<string>? services = null;
        var noLiveView = false;
        int? limit = null;
        var help = args.Length == 0;

        for (var i = 0; i < args.Length; i++)
        {
            var argument = args[i];
            if (argument is "-h" or "--help" or "/?")
            {
                help = true;
                continue;
            }
            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                command = command is null
                    ? argument.Trim().ToLowerInvariant()
                    : throw new FormatException($"nieoczekiwany argument „{argument}” (polecenie już podano: {command})");
                continue;
            }

            var equals = argument.IndexOf('=');
            var name = equals < 0 ? argument : argument[..equals];
            if (name == "--bez-widoku")
            {
                noLiveView = true;
                continue;
            }

            string Value()
            {
                if (equals >= 0)
                    return argument[(equals + 1)..];
                return i + 1 < args.Length ? args[++i] : throw new FormatException($"opcja {name} wymaga wartości");
            }

            switch (name)
            {
                case "--backend":
                    backend = Value().Trim().ToLowerInvariant();
                    if (backend is not ("kontener" or "chmura"))
                        throw new FormatException($"opcja {name}: dozwolone wartości to kontener i chmura (podano: „{backend}”)");
                    break;
                case "--repo":
                    repo = Value().Trim();
                    break;
                case "--galaz":
                    branch = Value().Trim();
                    break;
                case "--zlecenie":
                    order = Value();
                    break;
                case "--uslugi":
                    services = [.. Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(u => u.ToLowerInvariant())];
                    break;
                case "--limit-minut":
                    var text = Value();
                    limit = int.TryParse(text, out var minutes) && minutes > 0
                        ? minutes
                        : throw new FormatException($"opcja {name}: oczekiwano dodatniej liczby minut (podano: „{text}”)");
                    break;
                default:
                    throw new FormatException($"nieznana opcja {name}");
            }
        }

        return new FactoryArguments(command ?? "", backend, repo, branch, services, order, noLiveView, limit, help);
    }
}
