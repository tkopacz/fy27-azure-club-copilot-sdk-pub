using AzureClub.P4.Factory;

namespace AzureClub.P4.Factory.Tests;

/// <summary>Nagrywa polecenia podman i odpowiada według skryptu: pierwszy pasujący fragment polecenia wygrywa, domyślnie sukces.</summary>
internal sealed class FakePodman : IPodman
{
    private readonly List<(string Fragment, CommandResult Result)> _script = [];
    private readonly List<string> _commands = [];
    private readonly List<IReadOnlyDictionary<string, string?>?> _environments = [];

    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_commands)
                return [.. _commands];
        }
    }

    public IReadOnlyList<IReadOnlyDictionary<string, string?>?> Environments
    {
        get
        {
            lock (_commands)
                return [.. _environments];
        }
    }

    public FakePodman Respond(string fragment, int code, string output = "", string errors = "")
    {
        _script.Add((fragment, new CommandResult(code, output, errors)));
        return this;
    }

    public Task<CommandResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken ct = default,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        var command = string.Join(' ', arguments);
        lock (_commands)
        {
            _commands.Add(command);
            _environments.Add(environment);
        }
        var response = _script.FirstOrDefault(s => command.Contains(s.Fragment, StringComparison.Ordinal));
        return Task.FromResult(response.Fragment is null ? new CommandResult(0, "", "") : response.Result);
    }
}
