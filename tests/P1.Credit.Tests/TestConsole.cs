using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureClub.P1.Credit.Tests;

/// <summary>Wejście konsoli sterowane testem: kolejka klawiszy zamiast klawiatury.</summary>
internal sealed class KeyInput : IAnsiConsoleInput
{
    private readonly Queue<ConsoleKeyInfo> _keys = new();

    public int Remaining => _keys.Count;

    public KeyInput Text(string text)
    {
        foreach (var character in text) _keys.Enqueue(new ConsoleKeyInfo(character, ConsoleKey.A, false, false, false));
        return this;
    }

    public KeyInput Enter()
    {
        _keys.Enqueue(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false));
        return this;
    }

    public KeyInput Down()
    {
        _keys.Enqueue(new ConsoleKeyInfo('\0', ConsoleKey.DownArrow, false, false, false));
        return this;
    }

    public bool IsKeyAvailable() => _keys.Count > 0;

    public ConsoleKeyInfo? ReadKey(bool intercept) =>
        _keys.Count > 0 ? _keys.Dequeue() : throw new InvalidOperationException("Test nie przygotował dalszych klawiszy (program czeka na wejście).");

    public async Task<ConsoleKeyInfo?> ReadKeyAsync(bool intercept, CancellationToken ct)
    {
        // jak prawdziwa klawiatura: bez klawisza czeka, dopóki nie zostanie anulowane
        if (_keys.Count == 0 && ct.CanBeCanceled) await Task.Delay(Timeout.Infinite, ct);
        return ReadKey(intercept);
    }
}

/// <summary>Konsola Spectre bez kolorów z własnym wejściem; <see cref="Output"/> to cały wypisany tekst.</summary>
internal sealed class TestConsole : IAnsiConsole
{
    private readonly StringWriter _output = new();
    private readonly IAnsiConsole _console;

    public TestConsole(bool interactive = true, int width = 220, bool ansi = false)
    {
        _console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = ansi ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(_output),
            Interactive = interactive ? InteractionSupport.Yes : InteractionSupport.No,
        });
        _console.Profile.Width = width;
    }

    public KeyInput Keys { get; } = new();

    /// <summary>Wypisany tekst z NBSP (separator tysięcy w pl-PL) zamienionym na zwykłą spację.</summary>
    public string Output
    {
        get
        {
            lock (_output) return _output.ToString().Replace('\u00A0', ' ').Replace('\u202F', ' ');
        }
    }

    public Profile Profile => _console.Profile;

    public IAnsiConsoleCursor Cursor => _console.Cursor;

    public IAnsiConsoleInput Input => Keys;

    public IExclusivityMode ExclusivityMode => _console.ExclusivityMode;

    public RenderPipeline Pipeline => _console.Pipeline;

    public void Clear(bool home) => _console.Clear(home);

    public void Write(IRenderable renderable)
    {
        lock (_output) _console.Write(renderable);
    }

    public void WriteAnsi(Action<AnsiWriter> action)
    {
        lock (_output) _console.WriteAnsi(action);
    }
}
