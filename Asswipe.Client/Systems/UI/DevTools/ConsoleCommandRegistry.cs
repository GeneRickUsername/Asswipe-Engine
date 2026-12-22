using System.Text;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>Name â†’ command table with alias support, tokenizer and prefix completion.</summary>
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

    /// <summary>Makes an already registered command <see cref="ConsoleCommand.Secret"/>.</summary>
    public void HideArguments(string name)
    {
        var command = _byName[name];
        var secret = command with { Secret = true };
        _commands[_commands.IndexOf(command)] = secret;
        _byName[name] = secret;
        foreach (var alias in secret.Aliases) _byName[alias] = secret;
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

