using AzureClub.P4.Factory;

namespace AzureClub.P4.Factory.Tests;

public sealed class TestResultsTests
{
    [Fact]
    public void Passed_tests_are_ok_with_counts()
    {
        var result = TestResults.Parse(0, "Passed!  - Failed:     0, Passed:     5, Skipped:     0, Total:     5, Duration: 2 s - Catalog.Api.Tests.dll (net10.0)");

        result.Ok.ShouldBeTrue();
        result.Passed.ShouldBe(5);
        result.Summary.ShouldContain("przeszło 5");
    }

    [Fact]
    public void Failed_test_is_failure_even_with_exit_code_zero()
    {
        var result = TestResults.Parse(0, "Failed!  - Failed:     1, Passed:     4, Skipped:     0, Total:     5, Duration: 2 s - X.dll (net10.0)");

        result.Ok.ShouldBeFalse();
        result.Failed.ShouldBe(1);
    }

    [Fact]
    public void No_tests_is_failure_because_green_zero_proves_nothing()
    {
        var result = TestResults.Parse(0, "Passed!  - Failed:     0, Passed:     0, Skipped:     0, Total:     0, Duration: 1 ms - X.dll (net10.0)");

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("żadnego testu");
    }

    [Fact]
    public void Nonzero_code_without_summary_is_build_error_with_first_errors()
    {
        var output = """
            Program.cs(10,5): error CS1002: ; expected [X.csproj]
            Program.cs(11,5): error CS1002: ; expected [X.csproj]
            Build FAILED.
            """;

        var result = TestResults.Parse(1, output);

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("CS1002");
    }

    [Fact]
    public void Multiple_test_projects_sum_counts()
    {
        var output = """
            Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 1 s - A.dll (net10.0)
            Passed!  - Failed:     0, Passed:     2, Skipped:     1, Total:     3, Duration: 1 s - B.dll (net10.0)
            """;

        var result = TestResults.Parse(0, output);

        result.Passed.ShouldBe(5);
        result.Skipped.ShouldBe(1);
    }

    [Fact]
    public void Too_long_output_is_truncated_at_end_with_note()
    {
        var output = string.Join('\n', Enumerable.Range(0, 400).Select(i => $"linia {i} error CS0000: problem {i}"));

        var result = TestResults.Parse(1, output);

        result.Summary.Length.ShouldBeLessThan(1500);
    }
}
