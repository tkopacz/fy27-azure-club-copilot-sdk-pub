namespace AzureClub.Credit.Agent;

/// <summary>Rozdziela prompt Markdown na sekcje według nagłówków pierwszego poziomu (<c># Nazwa</c>).</summary>
public static class PromptSections
{
    public static IReadOnlyDictionary<string, string> Split(string text)
    {
        var sections = new Dictionary<string, string>(StringComparer.Ordinal);
        string? name = null;
        var content = new List<string>();

        void Close()
        {
            if (name is not null) sections[name] = string.Join('\n', content).Trim();
            content.Clear();
        }

        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                Close();
                name = line[2..].Trim();
            }
            else
            {
                content.Add(line);
            }
        }
        Close();
        return sections;
    }
}
