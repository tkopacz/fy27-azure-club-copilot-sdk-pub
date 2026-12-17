namespace AzureClub.P0.Start;

public sealed record OpenRouterSettings(string ApiKey, string Model)
{
    public static OpenRouterSettings Load(StartArguments args, string directory, Func<string, string?> environment)
    {
        var values = ReadFile(FindFile(directory));
        string? Value(string name) => environment(name) ?? values.GetValueOrDefault(name);

        var key = Value("OPENROUTER_API_KEY");
        var model = args.Model == "auto" ? Value("OPENROUTER_MODEL") : args.Model;
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("--openrouter wymaga OPENROUTER_API_KEY w środowisku lub pliku src/P0.Start/.env.");
        if (string.IsNullOrWhiteSpace(model) || model == "auto")
            throw new ArgumentException("--openrouter wymaga OPENROUTER_MODEL lub jawnej opcji --model z identyfikatorem modelu OpenRouter.");
        return new OpenRouterSettings(key, model);
    }

    private static string? FindFile(string directory)
    {
        for (var current = new DirectoryInfo(Path.GetFullPath(directory)); current is not null; current = current.Parent)
        {
            var candidate = current.Name == "P0.Start" ? Path.Combine(current.FullName, ".env")
                : Path.Combine(current.FullName, "src", "P0.Start", ".env");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static Dictionary<string, string> ReadFile(string? path)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (path is null) return result;
        var lineNumber = 0;
        foreach (var raw in File.ReadLines(path))
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var separator = line.IndexOf('=');
            if (separator <= 0) throw new FormatException($"Nieprawidłowy wpis .env w linii {lineNumber}.");
            var name = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (value.StartsWith('"') || value.StartsWith('\''))
            {
                if (value.Length < 2 || value[^1] != value[0])
                    throw new FormatException($"Niedomknięty cudzysłów w .env w linii {lineNumber}.");
                value = value[1..^1];
            }
            if (!result.TryAdd(name, value)) throw new FormatException($"Powtórzony wpis .env w linii {lineNumber}.");
        }
        return result;
    }
}
