using AzureClub.Shared;

namespace AzureClub.Generator;

/// <summary>Wspólny kontekst generatora: ziarno (te same pliki przy każdym uruchomieniu) i katalog danych.</summary>
public sealed record GeneratorContext(int Seed, string DataDirectory)
{
    /// <summary>Niezależny, deterministyczny generator liczb losowych dla zestawu danych (kolejność zestawów nie ma znaczenia).</summary>
    public Random NewRandom(string name) => new(unchecked(Seed * 397) ^ Fnv1a(name));

    public string PathTo(params string[] parts) => Path.Combine([DataDirectory, .. parts]);

    public void Write(string relativePath, string content)
    {
        var path = PathTo(relativePath.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // LF i UTF-8 bez BOM: te same bajty na każdym systemie.
        File.WriteAllText(path, content.ReplaceLineEndings("\n"), new System.Text.UTF8Encoding(false));
    }

    private static int Fnv1a(string text)
    {
        var hash = 2166136261u;
        foreach (var character in text)
        {
            hash ^= character;
            hash *= 16777619u;
        }
        return unchecked((int)hash);
    }
}

public static class Program
{
    private static readonly (string Option, string Name, Action<GeneratorContext> Generate)[] DataSets =
    [
        ("--kredyt", "kredyt", CreditData.Generate),
        ("--ksef", "ksef", KsefData.Generate),
        ("--zgloszenia", "zgloszenia", TicketsData.Generate),
        ("--reklamacje", "reklamacje", ComplaintsData.Generate),
        ("--repo-sklep", "repo-sklep", ShopRepoData.Generate),
    ];

    public static int Main(string[] args)
    {
        var seed = 20261217;
        var directory = Repo.Data();
        var selected = new List<(string Option, string Name, Action<GeneratorContext> Generate)>();

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--ziarno" when i + 1 < args.Length:
                    seed = int.Parse(args[++i]);
                    break;
                case "--wyjscie" when i + 1 < args.Length:
                    directory = Path.GetFullPath(args[++i]);
                    break;
                case "--wszystko":
                    selected.AddRange(DataSets);
                    break;
                default:
                    var dataSet = DataSets.FirstOrDefault(z => z.Option == args[i]);
                    if (dataSet.Generate is null)
                    {
                        Console.Error.WriteLine($"Nieznana opcja: {args[i]}");
                        Console.Error.WriteLine("Użycie: dotnet run --project dane/Generator -- --wszystko | --kredyt | --ksef | --zgloszenia | --reklamacje | --repo-sklep [--ziarno N] [--wyjscie KATALOG]");
                        return 2;
                    }
                    selected.Add(dataSet);
                    break;
            }
        }

        if (selected.Count == 0)
        {
            Console.Error.WriteLine("Nie wybrano zestawu danych (np. --wszystko).");
            return 2;
        }

        var context = new GeneratorContext(seed, directory);
        foreach (var (_, name, generate) in selected.DistinctBy(z => z.Name))
        {
            Console.WriteLine($"Generuję zestaw „{name}” (ziarno {seed}) → {context.PathTo(name)}");
            generate(context);
        }
        return 0;
    }
}
