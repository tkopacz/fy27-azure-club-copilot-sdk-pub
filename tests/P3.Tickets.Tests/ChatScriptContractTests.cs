using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AzureClub.Shared;
using AzureClub.Tickets.Endpoints;

namespace P3.Tickets.Tests;

/// <summary>Kontrakt przeglądarka ↔ serwer: <c>chat.js</c> wysyła ciała żądań pod kluczami, których oczekują rekordy żądań.</summary>
public sealed class ChatScriptContractTests
{
    private static readonly string Script = File.ReadAllText(Path.Combine(Repo.Root, "src", "P3.Tickets", "wwwroot", "js", "chat.js"));

    [Theory]
    [InlineData("/wiadomosci", typeof(MessageRequest), nameof(MessageRequest.Text))]
    [InlineData("/zgody/", typeof(ConsentDecisionRequest), nameof(ConsentDecisionRequest.Decision))]
    [InlineData("/eskaluj", typeof(EscalationRequest), nameof(EscalationRequest.Reason))]
    public void Request_body_uses_server_wire_key(string route, Type requestType, string property)
    {
        var wireKey = requestType.GetProperty(property)!.GetCustomAttribute<JsonPropertyNameAttribute>()!.Name;
        var call = Script.Split('\n').Single(l => l.Contains("sendJson(") && l.Contains(route));

        var bodyKey = Regex.Match(call, @"'POST',\s*\{\s*(\w+)").Groups[1].Value;

        bodyKey.ShouldBe(wireKey);
    }

    [Fact]
    public void Request_helper_spreads_its_own_options_parameter()
    {
        var helper = Regex.Match(Script, @"const request = async \(\w+, (\w+) = \{\}\) => \{[\s\S]*?\.\.\.(\w+)");

        helper.Success.ShouldBeTrue();
        helper.Groups[2].Value.ShouldBe(helper.Groups[1].Value);
    }
}
