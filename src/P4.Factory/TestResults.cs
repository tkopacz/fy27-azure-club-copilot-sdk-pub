using System.Text.RegularExpressions;

namespace AzureClub.P4.Factory;

/// <summary>Wynik <c>dotnet test</c> odczytany przez host z kodu wyjścia i wiersza podsumowania; deklaracja modelu się nie liczy.</summary>
public sealed partial record TestResults(bool Ok, int Passed, int Failed, int Skipped, string Summary)
{
    private const int MaxChars = 1200;

    public static TestResults Parse(int exitCode, string output)
    {
        int passed = 0, failed = 0, skipped = 0;
        var found = false;
        foreach (Match match in SummaryPattern().Matches(output))
        {
            found = true;
            failed += int.Parse(match.Groups["f"].Value);
            passed += int.Parse(match.Groups["p"].Value);
            skipped += int.Parse(match.Groups["s"].Value);
        }

        if (!found)
        {
            var errors = output.Split('\n').Select(l => l.Trim())
                .Where(l => l.Contains(": error ", StringComparison.Ordinal) || l.Contains("Build FAILED", StringComparison.OrdinalIgnoreCase))
                .Distinct().Take(8);
            var description = string.Join("; ", errors);
            if (string.IsNullOrWhiteSpace(description))
                description = Truncate(output.Trim());
            return new TestResults(false, 0, 0, 0, $"brak podsumowania testów (kod wyjścia {exitCode}): {Truncate(description)}");
        }

        if (passed + failed == 0)
            return new TestResults(false, 0, 0, skipped, "uruchomiono 0 testów: bramka wymaga co najmniej jednego zaliczonego testu, nie znaleziono żadnego testu");

        var ok = exitCode == 0 && failed == 0;
        var summary = $"przeszło {passed}, niezaliczone {failed}, pominięte {skipped}";
        if (!ok && failed > 0)
        {
            var failedNames = output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("Failed ", StringComparison.Ordinal)).Take(8);
            summary += ": " + Truncate(string.Join("; ", failedNames));
        }
        return new TestResults(ok, passed, failed, skipped, summary);
    }

    private static string Truncate(string text) => text.Length <= MaxChars ? text : text[..MaxChars] + "… (skrócono)";

    [GeneratedRegex(@"(?:Passed|Failed)!\s+-\s+Failed:\s+(?<f>\d+),\s+Passed:\s+(?<p>\d+),\s+Skipped:\s+(?<s>\d+)")]
    private static partial Regex SummaryPattern();
}
