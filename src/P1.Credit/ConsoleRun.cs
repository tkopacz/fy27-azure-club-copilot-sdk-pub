using System.Text.Json;
using AzureClub.Credit.Agent;
using AzureClub.Credit.Domain;
using AzureClub.Shared;
using Spectre.Console;

namespace AzureClub.P1.Credit;

/// <summary>Sesja oceny wniosku (w programie: <see cref="AgentSession"/>); wydzielona, żeby przebieg konsoli dało się testować bez modelu.</summary>
internal interface IEvaluationSession
{
    Task<TurnResult<Recommendation>> EvaluateAsync(CancellationToken ct);

    Task<TurnResult<Recommendation>> ContinueAsync(string command, CancellationToken ct);
}

internal sealed class AgentEvaluationSession(AgentSession session) : IEvaluationSession
{
    public Task<TurnResult<Recommendation>> EvaluateAsync(CancellationToken ct) => session.EvaluateAsync(ct);

    public Task<TurnResult<Recommendation>> ContinueAsync(string command, CancellationToken ct) => session.ContinueAsync(command, ct);
}

/// <summary>Kody wyjścia programu.</summary>
internal static class ExitCode
{
    public const int Ok = 0;
    public const int InvalidArguments = 1;
    public const int ManualReview = 2;
    public const int Cancelled = 130;
}

/// <summary>
/// Przebieg przykładu 1: tura 1 (ocena) → polecenia analityka (<c>zgoda W-…</c>) → tura w tej samej sesji
/// („Zgoda na BIK zarejestrowana; uzupełnić ocenę.”) → zapis wyniku. Każda poprawna rekomendacja jest zapisywana w <c>rekomendacja.json</c>.
/// </summary>
internal sealed class ConsoleRun(
    IEvaluationSession session,
    CustomerConsents consents,
    Audit audit,
    IAnsiConsole console,
    ICommandSource commands,
    string applicationId,
    string outputDirectory)
{
    public const string CommandAfterConsent = "Zgoda na BIK zarejestrowana; uzupełnić ocenę.";

    public string RecommendationFile => Path.Combine(outputDirectory, "rekomendacja.json");

    public async Task<int> RunAsync(CancellationToken ct)
    {
        console.MarkupLine("[bold]Tura 1:[/] ocena wniosku według polityki kredytowej…");
        var turn = 1;
        var result = await session.EvaluateAsync(ct);
        if (!CompleteTurn(result, turn)) return ExitCode.ManualReview;

        while (!consents.HasBikConsent(applicationId))
        {
            var text = commands.Next($"Polecenie (zgoda {applicationId} | pomoc | koniec)");
            if (text is null)
            {
                console.MarkupLine("[grey]Brak dalszych poleceń — kończę bez zgody na BIK; ocena jest wstępna.[/]");
                audit.Host("koniec.bez-zgody-bik");
                return ExitCode.Ok;
            }

            switch (CommandParser.Parse(text))
            {
                case ExitCommand:
                    console.MarkupLine("[grey]Koniec pracy bez zgody na BIK; ocena jest wstępna.[/]");
                    audit.Host("koniec.bez-zgody-bik");
                    return ExitCode.Ok;
                case HelpCommand:
                    console.MarkupLine($"Polecenia: [bold]zgoda {Markup.Escape(applicationId)}[/] — rejestruje zgodę klienta na BIK i uzupełnia ocenę; [bold]koniec[/] — wyjście.");
                    break;
                case ConsentCommand consent when !string.Equals(consent.ApplicationId, applicationId, StringComparison.OrdinalIgnoreCase):
                    console.MarkupLine($"[red]Polecenie „zgoda” wymaga numeru bieżącego wniosku: zgoda {Markup.Escape(applicationId)}.[/]");
                    break;
                case ConsentCommand:
                    consents.RegisterBik(applicationId);
                    audit.Host("zgoda.zarejestrowana", applicationId);
                    console.MarkupLine($"[green]Zarejestrowano zgodę klienta na zapytanie BIK dla {Markup.Escape(applicationId)}.[/]");
                    console.MarkupLine($"[bold]Tura {++turn}:[/] uzupełnienie oceny o dane BIK…");
                    result = await session.ContinueAsync(CommandAfterConsent, ct);
                    if (!CompleteTurn(result, turn)) return ExitCode.ManualReview;
                    break;
                case UnknownCommand unknown:
                    console.MarkupLine($"[red]Nieznane polecenie „{Markup.Escape(unknown.Text)}”.[/] Wpisz [bold]pomoc[/].");
                    break;
            }
        }

        return ExitCode.Ok;
    }

    private bool CompleteTurn(TurnResult<Recommendation> result, int turn)
    {
        if (result.Status == TurnStatus.Ok && result.Value is { } recommendation)
        {
            ResultPresenter.Show(console, recommendation, turn);
            ResultStore.SaveRecommendation(RecommendationFile, recommendation);
            console.MarkupLine($"[grey]Zapisano: {Markup.Escape(ResultPresenter.DisplayPath(RecommendationFile))}[/]");
            return true;
        }

        var status = result.Status.DisplayName();
        ResultPresenter.Error(console, $"Tura {turn}: {status} — do ręcznej analizy (rekomendacja nie przeszła walidacji lub tura się nie powiodła).", result.Errors);
        audit.Host("do-recznej-analizy", $"tura {turn}: {status}");
        return false;
    }

}

internal static class ResultStore
{
    public static void SaveRecommendation(string file, Recommendation recommendation)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file, JsonSerializer.Serialize(recommendation, Json.IndentedOptions));
    }

    public static Recommendation? Load(string file) =>
        JsonSerializer.Deserialize<Recommendation>(File.ReadAllText(file), Json.Options);
}
