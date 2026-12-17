using Microsoft.Copilot;

namespace AzureClub.P4.Factory.Tests;

/// <summary>Fabryki żądań zgody: SDK wymaga wielu pól, a testy polityki interesuje tylko kilka z nich.</summary>
internal static class PermissionRequests
{
    public static PermissionWriteFileEdit Edit(string path) =>
        new() { After = new PermissionWriteFileContent { Path = path, Content = "" } };

    public static PermissionRequestWrite Write(string file, params PermissionWriteFileEdit[] edits) => new()
    {
        FileName = file,
        CanOfferSessionApproval = false,
        Diff = "",
        Intention = "test",
        FileEdits = edits.Length == 0 ? null : edits,
    };

    public static PermissionRequestRead Read(string path) => new() { Path = path, Intention = "test" };

    public static PermissionRequestShell Shell(string command, bool redirect = false, string[]? paths = null, bool? bypass = null) => new()
    {
        FullCommandText = command,
        CanOfferSessionApproval = false,
        Commands = [],
        HasWriteFileRedirection = redirect,
        Intention = "test",
        PossiblePaths = paths ?? [],
        PossibleUrls = [],
        RequestSandboxBypass = bypass,
    };

    public static PermissionRequestUrl Url(string address) => new() { Url = address, Intention = "test" };

    public static PermissionRequestMcp Mcp() => new() { ReadOnly = true, ServerName = "serwer", ToolName = "narzedzie", ToolTitle = "narzędzie" };

    public static PermissionRequestCustomTool CustomTool(string name) => new() { ToolName = name, ToolDescription = "test" };
}
