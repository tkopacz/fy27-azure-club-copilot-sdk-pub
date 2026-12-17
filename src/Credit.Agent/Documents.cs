using System.Text.Json;
using System.Text.RegularExpressions;
using AzureClub.Credit.Domain;
using AzureClub.Shared;
using System.Text.Json.Serialization;

namespace AzureClub.Credit.Agent;

public sealed record DocumentInfo(string Id, [property: JsonPropertyName("nazwa")] string Name, [property: JsonPropertyName("liczbaStron")] int PageCount);

public sealed record DocumentPage(string DocId, [property: JsonPropertyName("strona")] int Page, [property: JsonPropertyName("tekst")] string Text);

/// <summary>Błąd użycia dokumentów (nieznany wniosek, dokument spoza zakresu, strona poza dokumentem); komunikat trafia do modelu.</summary>
public sealed class DocumentError(string message) : Exception(message);

/// <summary>
/// Dokumenty wniosków: tekst stron z plików <c>.md</c> (<c>&lt;!-- strona N --&gt;</c>) obok plików PDF.
/// <see cref="Narrow"/> daje widok ograniczony do wskazanych dokumentów (np. wyłącznie D5 w kroku „Operat” przykładu 5).
/// </summary>
public sealed partial class Documents
{
    private readonly string _directory;
    private readonly HashSet<string>? _allowed;
    private readonly Dictionary<string, LoadedApplication> _cache;
    private readonly object _lock = new();

    public Documents(string creditDirectory)
    {
        _directory = Path.GetFullPath(creditDirectory);
        _cache = new(StringComparer.Ordinal);
    }

    private Documents(Documents source, HashSet<string> allowed)
    {
        _directory = source._directory;
        _cache = source._cache;
        _lock = source._lock;
        _allowed = allowed;
    }

    /// <summary>Katalog danych kredytowych (<c>dane/kredyt</c>).</summary>
    public string CreditDirectory => _directory;

    /// <summary>Widok tylko z wymienionymi dokumentami wniosku (np. <c>Zawez("D5")</c>).</summary>
    public Documents Narrow(params string[] documentIds) =>
        new(this, new HashSet<string>(documentIds, StringComparer.OrdinalIgnoreCase));

    public LoanApplication Application(string applicationId) => Load(applicationId).Application;

    public IReadOnlyList<DocumentInfo> List(string applicationId) =>
        Load(applicationId).Application.Documents
            .Where(d => IsAllowed(d.Id))
            .Select(d => new DocumentInfo(d.Id, d.Name, d.PageCount))
            .ToList();

    public DocumentPage Page(string applicationId, string docId, int page)
    {
        var application = Load(applicationId);
        var document = application.Application.Documents.FirstOrDefault(d => string.Equals(d.Id, docId, StringComparison.OrdinalIgnoreCase));
        if (document is null || !IsAllowed(document.Id))
            throw new DocumentError($"Dokument „{docId}” nie należy do wniosku {applicationId} albo jest poza zakresem tego narzędzia (dostępne: {string.Join(", ", List(applicationId).Select(d => d.Id))}).");

        var pages = application.Pages(document);
        if (page < 1 || page > pages.Count)
            throw new DocumentError($"Dokument {document.Id} ma {pages.Count} str.; nie ma strony {page}.");
        return new DocumentPage(document.Id, page, pages[page - 1]);
    }

    public bool TryPage(string applicationId, string docId, int page, out DocumentPage? result, out string? error)
    {
        try
        {
            result = Page(applicationId, docId, page);
            error = null;
            return true;
        }
        catch (DocumentError e)
        {
            result = null;
            error = e.Message;
            return false;
        }
    }

    private bool IsAllowed(string docId) => _allowed is null || _allowed.Contains(docId);

    private LoadedApplication Load(string applicationId)
    {
        if (!ApplicationIdPattern().IsMatch(applicationId))
            throw new DocumentError($"Niepoprawny identyfikator wniosku „{applicationId}”.");

        lock (_lock)
        {
            if (_cache.TryGetValue(applicationId, out var loaded)) return loaded;

            var applicationDirectory = Path.Combine(_directory, applicationId);
            var file = Path.Combine(applicationDirectory, "wniosek.json");
            if (!File.Exists(file))
                throw new DocumentError($"Nie znaleziono wniosku {applicationId}.");

            var application = JsonSerializer.Deserialize<LoanApplication>(File.ReadAllText(file), Json.Options)
                ?? throw new DocumentError($"Pusty plik wniosku {applicationId}.");
            return _cache[applicationId] = new LoadedApplication(application, applicationDirectory);
        }
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9-]{0,40}$")]
    private static partial Regex ApplicationIdPattern();

    [GeneratedRegex(@"<!--\s*strona\s+(\d+)\s*-->")]
    private static partial Regex PageMarker();

    private sealed class LoadedApplication(LoanApplication application, string directory)
    {
        private readonly Dictionary<string, IReadOnlyList<string>> _pages = new(StringComparer.Ordinal);

        public LoanApplication Application { get; } = application;

        public IReadOnlyList<string> Pages(ApplicationDocument document)
        {
            lock (_pages)
            {
                if (_pages.TryGetValue(document.Id, out var known)) return known;

                var file = Path.Combine(directory, Path.ChangeExtension(document.File, ".md"));
                if (!File.Exists(file))
                    throw new DocumentError($"Brak tekstu dokumentu {document.Id} ({Path.GetFileName(file)}).");
                return _pages[document.Id] = Split(File.ReadAllText(file));
            }
        }

        private static List<string> Split(string text)
        {
            // tekst przed pierwszym znacznikiem to nagłówek pliku (<!-- dokument: … -->), nie strona
            var parts = PageMarker().Split(text.ReplaceLineEndings("\n"));
            var pages = new List<string>();
            for (var i = 1; i + 1 < parts.Length; i += 2)
                pages.Add(parts[i + 1].Trim());
            return pages;
        }
    }
}
