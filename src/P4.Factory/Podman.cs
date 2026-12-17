using System.Diagnostics;
using System.Text;

namespace AzureClub.P4.Factory;

public sealed record CommandResult(int ExitCode, string Output, string Errors)
{
    public bool Ok => ExitCode == 0;

    /// <summary>Wyjście standardowe i błędów razem (dla logów i podsumowań).</summary>
    public string Combined => string.IsNullOrWhiteSpace(Errors) ? Output : $"{Output}{Environment.NewLine}{Errors}".Trim();
}

/// <summary>Jedyna droga hosta do kontenerów: <c>podman</c> (docker nie jest używany).</summary>
public interface IPodman
{
    /// <param name="arguments">Argumenty bez słowa „podman”.</param>
    /// <param name="environment">Zmienne środowiska procesu podman: <c>-e NAZWA</c> bez wartości bierze wartość stąd, więc sekret nie trafia do argumentów.</param>
    Task<CommandResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken ct = default,
        IReadOnlyDictionary<string, string?>? environment = null);
}

public sealed class PodmanCli(Action<string>? log = null) : IPodman
{
    public Task<CommandResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken ct = default,
        IReadOnlyDictionary<string, string?>? environment = null) =>
        ProcessRunner.RunAsync("podman", arguments, limit, ct, environment: environment, log: log);
}

/// <summary>Uruchamianie programów hosta bez powłoki (lista argumentów), z limitem czasu i maskowaniem sekretów w wyniku.</summary>
public static class ProcessRunner
{
    public static async Task<CommandResult> RunAsync(string file, IReadOnlyList<string> arguments, TimeSpan limit,
        CancellationToken ct = default, string? workingDirectory = null, IReadOnlyDictionary<string, string?>? environment = null,
        Action<string>? log = null, bool maskOutput = true)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (workingDirectory is not null)
            start.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        if (environment is not null)
            foreach (var (name, value) in environment)
                start.Environment[name] = value;

        log?.Invoke($"$ {file} {Masking.Mask(string.Join(' ', arguments.Select(Quote)))}");

        using var process = new Process { StartInfo = start };
        var output = new StringBuilder();
        var errors = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (errors) errors.AppendLine(e.Data); };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var exceeded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        exceeded.CancelAfter(limit);
        try
        {
            await process.WaitForExitAsync(exceeded.Token);
            // bez argumentu czeka też na opróżnienie asynchronicznie czytanych strumieni
            process.WaitForExit();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested)
                throw;
            return new CommandResult(124, Masking.Mask(output.ToString()),
                Masking.Mask($"{errors}przekroczono limit {limit.TotalSeconds:0} s: {file} {string.Join(' ', arguments.Take(3))}"));
        }

        return new CommandResult(process.ExitCode, Output(output.ToString().TrimEnd()), Output(errors.ToString().TrimEnd()));

        string Output(string text) => maskOutput ? Masking.Mask(text) : text;
    }

    private static string Quote(string argument) =>
        argument.Length == 0 || argument.Any(char.IsWhiteSpace) ? $"\"{argument}\"" : argument;
}
