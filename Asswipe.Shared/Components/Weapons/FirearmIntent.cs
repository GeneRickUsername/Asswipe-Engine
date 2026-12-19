using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Weapons;

/// <summary>Controller input for the firearm in hand (edge fields are consumed by FirearmSystem).</summary>
public struct FirearmIntent
{
    /// <summary>The firearm is the weapon in hand (the controller's loadout says so).</summary>
    public bool Drawn;
    /// <summary>Trigger held (finger on it; visuals).</summary>
    public bool Trigger;
    /// <summary>Edge: the trigger was pressed. Semi-automatic: one press, at most one hammer fall.</summary>
    public bool Pull;
    /// <summary>Edge: a handling step to start.</summary>
    public FirearmStep Step;
}

