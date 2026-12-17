namespace AzureClub.Shared;

/// <summary>Ścieżki repozytorium: korzeń (katalog z plikiem rozwiązania), dane, skills, wyniki.</summary>
public static class Repo
{
    private const string SolutionFile = "AzureClub.Examples.slnx";

    private static readonly Lazy<string> _root = new(() => FindRoot()
        ?? throw new DirectoryNotFoundException($"Nie znaleziono katalogu repozytorium ({SolutionFile}) powyżej {AppContext.BaseDirectory}."));

    public static string Root => _root.Value;

    public static string Data(params string[] parts) => Path.Combine([Root, "dane", .. parts]);

    public static string Skills(params string[] parts) => Path.Combine([Root, "skills", .. parts]);

    public static string Out(params string[] parts) => Path.Combine([Root, "out", .. parts]);

    private static string? FindRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, SolutionFile)))
                    return directory.FullName;
            }
        }
        return null;
    }
}

/// <summary>Wczytywanie promptów z plików <c>prompts/*.md</c> kopiowanych obok pliku wykonywalnego.</summary>
public static class Prompts
{
    public static string Load(string name, string? directory = null)
    {
        var path = Path.Combine(directory ?? Path.Combine(AppContext.BaseDirectory, "prompts"), name + ".md");
        return File.ReadAllText(path).Trim();
    }
}
