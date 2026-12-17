namespace AzureClub.Shared;

public static class RuntimeEnvironment
{
    /// <summary>
    /// Runtime w procesie jest natywny i leży w pakiecie SDK. Zmienna <c>COPILOT_CLI_PATH</c> wskazująca samodzielny plik
    /// Copilot CLI (bez <c>runtime.node</c> obok) przesłania wbudowany runtime i uniemożliwia start, dlatego dla tego
    /// procesu jest usuwana. Zmienna w profilu użytkownika pozostaje bez zmian.
    /// </summary>
    public static void PrepareInProcessRuntime(Action<string>? log = null)
    {
        var path = Environment.GetEnvironmentVariable("COPILOT_CLI_PATH");
        if (string.IsNullOrWhiteSpace(path)) return;

        var directory = Path.GetDirectoryName(path);
        var hasRuntime = directory is not null && File.Exists(Path.Combine(directory, "runtime.node"));
        if (hasRuntime) return;

        log?.Invoke($"COPILOT_CLI_PATH ({path}) nie zawiera runtime.node — dla tego procesu używany jest runtime z pakietu SDK.");
        Environment.SetEnvironmentVariable("COPILOT_CLI_PATH", null);
    }
}
