using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AzureClub.P5.CreditProcess.Pages;

public sealed class IndexModel(DecisionInbox inbox) : PageModel
{
    public IReadOnlyList<InboxRequest> Requests { get; private set; } = [];

    public void OnGet() => Requests = inbox.Pending;
}

public sealed class RequestModel(DecisionInbox inbox) : PageModel
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty] public string Author { get; set; } = "analityk";
    [BindProperty] public string Kind { get; set; } = nameof(DecisionKind.Yes);
    [BindProperty] public string? Amount { get; set; }
    [BindProperty] public string Justification { get; set; } = "";
    [BindProperty] public bool Accepted { get; set; }

    public InboxRequest? Current => inbox.Get(Id) is { Answered: false } p ? p : null;

    public IActionResult OnPost()
    {
        var current = Current;
        if (current is null)
            return RedirectToPage("Index");
        object response = current.Port == Ports.Acceptance
            ? new Acceptance(current.ApplicationId, Accepted, Author, string.IsNullOrWhiteSpace(Justification) ? null : Justification)
            : new Decision(current.ApplicationId, Enum.Parse<DecisionKind>(Kind), Amount is null ? null : Amounts.Parse(Amount), Author, Justification);
        inbox.Respond(current.Id, System.Text.Json.JsonSerializer.Serialize(response, DecisionInbox.ReadOptions));
        return RedirectToPage("Index");
    }
}

internal static class Amounts
{
    public static decimal? Parse(string text) =>
        decimal.TryParse(new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray()).Replace(',', '.'),
            System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var a) ? a : null;
}
