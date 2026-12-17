using System.Text.Json;
using AzureClub.Shared;
using System.Text.Json.Serialization;

namespace AzureClub.Credit.Agent;

/// <summary>Kody pytań do analityka (lista z skillu <c>polityka-kredytowa</c>); kod identyfikuje decyzję także w procesie bez konsoli (przykład 5).</summary>
public static class QuestionCodes
{
    public const string BusinessUnder12M = "DZIALALNOSC_PONIZEJ_12M";
    public const string MissingIncomeDocument = "BRAK_DOKUMENTU_DOCHODU";
    public const string DocumentMismatch = "NIEZGODNOSC_DOKUMENTOW";

    public const string AnswerInclude50 = "uwzględnić 50%";
    public const string AnswerExclude = "nie uwzględniać";

    private static readonly IReadOnlyDictionary<string, OpenQuestion> Catalog = new Dictionary<string, OpenQuestion>
    {
        [BusinessUnder12M] = new(BusinessUnder12M,
            "Działalność gospodarcza trwa krócej niż 12 miesięcy: czy uwzględnić 50% dochodu z działalności?",
            [AnswerInclude50, AnswerExclude]),
        [MissingIncomeDocument] = new(MissingIncomeDocument,
            "Brak dokumentu potwierdzającego deklarowany dochód.",
            ["uzupełnić dokumenty", "pominąć dochód"]),
        [DocumentMismatch] = new(DocumentMismatch,
            "Kwoty w dokumentach są ze sobą niezgodne.",
            ["wyjaśnić z klientem", "przyjąć niższą kwotę"]),
    };

    public static IReadOnlyCollection<string> All => Catalog.Keys.ToList();

    public static OpenQuestion? Get(string code) => Catalog.GetValueOrDefault(code);
}

/// <summary>Decyzje analityka zapisane dla wniosku (<c>decyzje-analityka.json</c>): odpowiedzi na pytania o kodach z <see cref="QuestionCodes"/>.</summary>
public sealed class AnalystDecisions
{
    private readonly IReadOnlyDictionary<string, string> _decisions;

    public AnalystDecisions(string applicationId, IReadOnlyDictionary<string, string> decisions)
    {
        ApplicationId = applicationId;
        _decisions = decisions;
    }

    public string ApplicationId { get; }

    public static AnalystDecisions Load(string creditDirectory, string applicationId)
    {
        var file = Path.Combine(creditDirectory, applicationId, "decyzje-analityka.json");
        if (!File.Exists(file)) return new AnalystDecisions(applicationId, new Dictionary<string, string>());

        var data = JsonSerializer.Deserialize<DecisionsFile>(File.ReadAllText(file), Json.Options);
        return new AnalystDecisions(applicationId, data?.Decisions ?? new Dictionary<string, string>());
    }

    /// <summary>Zapisana odpowiedź na pytanie o danym kodzie; null = proces musi zapytać analityka.</summary>
    public string? Answer(string code) => _decisions.GetValueOrDefault(code);

    /// <summary>Udział dochodu z działalności z odpowiedzi analityka („uwzględnić 50%” → 0,5, „nie uwzględniać” → 0); null dla innej odpowiedzi.</summary>
    public static decimal? BusinessShare(string? answer) =>
        QuoteText.Normalize(answer) switch
        {
            var o when o == QuoteText.Normalize(QuestionCodes.AnswerInclude50) => 0.5m,
            var o when o == QuoteText.Normalize(QuestionCodes.AnswerExclude) => 0m,
            _ => null,
        };

    /// <summary>Udział dochodu z działalności zapisany dla wniosku (decyzja <see cref="QuestionCodes.BusinessUnder12M"/>); null, gdy brak decyzji.</summary>
    public decimal? BusinessShare() => BusinessShare(Answer(QuestionCodes.BusinessUnder12M));

    private sealed record DecisionsFile([property: JsonPropertyName("wniosekId")] string? ApplicationId, [property: JsonPropertyName("decyzje")] Dictionary<string, string>? Decisions);
}
