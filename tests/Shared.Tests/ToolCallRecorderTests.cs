using System.ComponentModel;
using AzureClub.Shared;
using Microsoft.Extensions.AI;

namespace Shared.Tests;

public class ToolCallRecorderTests
{
    [Fact]
    public async Task Wrapped_tool_records_arguments_and_result()
    {
        var recorder = new ToolCallRecorder();
        var tool = recorder.Wrap(Tools.Define("dodaj", "Dodaje dwie liczby.",
            ([Description("pierwsza")] int a, [Description("druga")] int b) => new { suma = a + b }));

        var result = await tool.InvokeAsync(new AIFunctionArguments { ["a"] = 2, ["b"] = 3 });

        result.ShouldNotBeNull();
        var record = recorder.ForTool("dodaj").ShouldHaveSingleItem();
        record.Arguments.ShouldContain("\"a\":2");
        record.Result!.Value.GetProperty("suma").GetInt32().ShouldBe(5);
    }

    [Fact]
    public void Read_only_tool_skips_permission_and_writing_tool_requires_it()
    {
        var read = Tools.Define("odczyt", "Odczyt.", () => "ok");
        var write = Tools.Define("zapis", "Zapis.", () => "ok", readOnly: false);

        read.AdditionalProperties.ShouldContainKey("skip_permission");
        write.AdditionalProperties.ShouldNotContainKey("skip_permission");
    }
}
