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

public sealed record ConsoleCommand(string Name, string Usage, string Help, Action<ConsoleContext> Execute, string[] Aliases);

/// <summary>Name → command table with alias support, tokenizer and prefix completion.</summary>
public sealed class ConsoleCommandRegistry
{
    private readonly Dictionary<string, ConsoleCommand> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ConsoleCommand> _commands = new();

    public IReadOnlyList<ConsoleCommand> Commands => _commands;

    public void Register(string name, string usage, string help, Action<ConsoleContext> execute, params string[] aliases)
    {
        var command = new ConsoleCommand(name, usage, help, execute, aliases);
        _commands.Add(command);
        _byName[name] = command;
        foreach (var alias in aliases)
            _byName[alias] = command;
    }

    public bool TryGet(string name, out ConsoleCommand command) => _byName.TryGetValue(name, out command!);

    /// <summary>Names and aliases starting with <paramref name="prefix"/>, sorted.</summary>
    public List<string> Complete(string prefix) =>
        _byName.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).OrderBy(k => k).ToList();

    /// <summary>Splits on whitespace; "double quotes" group words.</summary>
    public static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, any = false;

        foreach (char c in line)
        {
            if (c == '"') { quoted = !quoted; any = true; continue; }

            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) tokens.Add(current.ToString());
                current.Clear();
                any = false;
                continue;
            }

            current.Append(c);
            any = true;
        }

        if (any) tokens.Add(current.ToString());
        return tokens;
    }
}
