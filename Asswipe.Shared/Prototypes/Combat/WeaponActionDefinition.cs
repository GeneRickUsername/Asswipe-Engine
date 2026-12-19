using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// One action of the weapon, as a loop of keys. Channels are eased between keys; each key's <see cref="WeaponActionKey.Event"/>
/// fires once when playback passes it (and runs the weapon's mechanics: a trigger pull, dropping or seating a magazine,
/// racking, checking the chamber...).
/// </summary>
public sealed class WeaponActionDefinition
{
    public string Name = "Action";
    /// <summary>Firearm handling step this action animates in game (its duration sets the step's length). None = editor/custom only.</summary>
    public FirearmStep Step = FirearmStep.None;
    /// <summary>Plays the trigger pull and the action cycling (the first key's time is the trigger break).</summary>
    public bool OnFire;
    public bool Loop;
    public float Duration = 0.5f;
    public List<WeaponActionKey> Keys = new();
}

