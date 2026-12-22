namespace Asswipe.Client.Systems.UI.DevTools;

public sealed record ConsoleCommand(string Name, string Usage, string Help, Action<ConsoleContext> Execute, string[] Aliases)
{
    /// <summary>Its arguments after the first are a password: not echoed, and the line is kept out of history.</summary>
    public bool Secret { get; init; }
}

