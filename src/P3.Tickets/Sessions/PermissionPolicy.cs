using System.Text.Json;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace AzureClub.Tickets.Sessions;

/// <summary>
/// <c>OnRequest</c> sesji klienta: tylko własne narzędzie zapisu <c>create_return</c> może dostać zgodę, i to wyłącznie od klienta;
/// wszystko pozostałe jest odrzucane bez pytania (domyślna odmowa).
/// </summary>
public static class PermissionPolicy
{
    public const string ReturnToolName = "create_return";

    public static Func<PermissionRequest, PermissionInvocation, Task<PermissionDecision>> For(
        string sessionId, ConsentBroker broker, Action<ConsentRequest> notify) =>
        async (request, _) =>
        {
            if (request is not PermissionRequestCustomTool { ToolName: ReturnToolName } tool)
                return PermissionDecision.Reject("poza zakresem obsługi klienta");

            var decision = await broker.RequestAsync(sessionId, ReturnToolName, Describe(tool.Args), tool.Args, notify, CancellationToken.None);
            return decision switch
            {
                ConsentDecision.Granted => PermissionDecision.ApproveOnce(),
                ConsentDecision.NoDecision => PermissionDecision.Reject("klient nie podjął decyzji w wyznaczonym czasie"),
                _ => PermissionDecision.Reject("klient odmówił zgody"),
            };
        };

    private static string Describe(JsonElement? arguments)
    {
        if (arguments is not { ValueKind: JsonValueKind.Object } a) return "Zarejestrować zwrot zamówienia.";
        var order = a.TryGetProperty("orderId", out var id) ? id.ToString() : "?";
        var reason = a.TryGetProperty("powod", out var p) ? p.ToString() : "";
        return $"Zarejestrować zwrot zamówienia {order}" + (reason.Length > 0 ? $" (powód: {reason})." : ".");
    }
}
