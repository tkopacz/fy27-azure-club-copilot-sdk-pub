using AzureClub.P4.Factory;

namespace AzureClub.P4.Factory.Tests;

public sealed class MaskingTests
{
    [Fact]
    public void Registered_secret_disappears_from_text()
    {
        Masking.Register("sekret-polaczenia-12345");

        var text = Masking.Mask("COPILOT_CONNECTION_TOKEN=sekret-polaczenia-12345 uruchomiono");

        text.ShouldNotContain("sekret-polaczenia-12345");
        text.ShouldContain("***");
    }

    [Theory]
    [InlineData("gho_0123456789abcdefghijklmnopqrstuvwxyzAB")]
    [InlineData("ghp_0123456789abcdefghijklmnopqrstuvwxyzAB")]
    [InlineData("ghs_0123456789abcdefghijklmnopqrstuvwxyzAB")]
    [InlineData("github_pat_11ABCDEFG0123456789_abcdefghijklmnopqrstuvwxyz")]
    public void GitHub_tokens_are_masked_even_unregistered(string token)
    {
        var text = Masking.Mask($"Authorization: Bearer {token}");

        text.ShouldNotContain(token);
        text.ShouldContain("***");
    }

    [Fact]
    public void Plain_text_and_null_are_unchanged()
    {
        Masking.Mask("dotnet test: Passed 5").ShouldBe("dotnet test: Passed 5");
        Masking.Mask(null).ShouldBe("");
    }

    [Fact]
    public void Worker_masks_secrets_in_events_error_and_gate_results()
    {
        const string token = "ghp_0123456789abcdefghijklmnopqrstuvwxyzAB";
        var worker = new Worker("ab12", "catalog", "zadanie", "kontener");

        worker.Report($"worker (deklaracja): printenv → {token}");
        worker.Error = $"niepowodzenie z tokenem {token}";
        worker.RecordTests(new GateResult(false, $"testy: {token}"));
        worker.RecordReview(new GateResult(false, $"uwagi: {token}", new ReviewVerdict("uwagi", [$"sekret {token}"])));

        worker.LastEvent.ShouldNotBeNull().ShouldNotContain(token);
        worker.Verdict.ShouldNotBeNull().Comments.ShouldAllBe(u => !u.Contains(token));
        worker.RecentEvents.ShouldAllBe(z => !z.Description.Contains(token));
        worker.Error.ShouldNotBeNull().ShouldNotContain(token);
        worker.TestsSummary.ShouldNotBeNull().ShouldNotContain(token);
        worker.ReviewSummary.ShouldNotBeNull().ShouldNotContain(token);
    }

    [Fact]
    public void Too_short_secrets_are_not_registered_to_avoid_mangling_text()
    {
        Masking.Register("ab");

        Masking.Mask("ab cd ab").ShouldBe("ab cd ab");
    }
}
