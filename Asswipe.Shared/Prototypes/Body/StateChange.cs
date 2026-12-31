namespace Asswipe.Shared.Prototypes.Body;

/// <summary>What a liquid freezes or boils into.</summary>
public sealed class StateChange
{
    /// <summary>The fluid it becomes.</summary>
    public string Into { get; set; } = string.Empty;
    /// <summary>Degrees Celsius, at normal pressure. Where it boils at any other pressure follows from <see cref="Heat"/>.</summary>
    public float At { get; set; }
    /// <summary>kJ per kg: taken in to melt or boil, given back to freeze or condense.</summary>
    public float Heat { get; set; }
}
