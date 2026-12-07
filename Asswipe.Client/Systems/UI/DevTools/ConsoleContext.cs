using System.Text;
using Asswipe.Shared.Components.UI;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>What a console command gets to work with: its arguments and a way to print.</summary>
public sealed class ConsoleContext
{
    private readonly Action<string, ConsoleLineKind> _print;

    public ConsoleContext(string commandLine, string[] args, Action<string, ConsoleLineKind> print)
    {
        CommandLine = commandLine;
        Args = args;
        _print = print;
    }

    /// <summary>The full line as typed.</summary>
    public string CommandLine { get; }

    /// <summary>Arguments after the command name (quotes removed).</summary>
    public string[] Args { get; }

    /// <summary>Everything after argument <paramref name="index"/>, joined back with spaces.</summary>
    public string Rest(int index) => index < Args.Length ? string.Join(' ', Args[index..]) : string.Empty;

    public void Print(string text) => _print(text, ConsoleLineKind.Output);
    public void Success(string text) => _print(text, ConsoleLineKind.Success);
    public void Error(string text) => _print(text, ConsoleLineKind.Error);
}

