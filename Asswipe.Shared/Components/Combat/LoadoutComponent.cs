using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Weapons a character carries (<c>- type: Loadout</c>), player and enemies alike. <see cref="Slots"/> are swapped
/// between (firearms, bows, blades, blunt weapons, throwables); an empty or thrown slot leaves the character unarmed
/// (<see cref="Unarmed"/>). <see cref="Offhand"/> holds a shield that guards alongside one-handed weapons.
/// </summary>
public struct LoadoutComponent : IComponent
{
    public List<ProtoId<CombatWeaponPrototype>> Slots;
    public ProtoId<CombatWeaponPrototype> Offhand;
    /// <summary>Weapon used with an empty hand (fists, claws).</summary>
    public ProtoId<CombatWeaponPrototype> Unarmed;
    /// <summary>The weapon in hand at spawn (a carried weapon's id; empty = bare-handed).</summary>
    public string Wielded;

    [YamlIgnore] public int Current;
    /// <summary>Rounds in the magazine / copies left, per slot.</summary>
    [YamlIgnore] public int[]? Counts;
    /// <summary>Slots whose weapon was thrown away.</summary>
    [YamlIgnore] public bool[]? Thrown;
    [YamlIgnore] public bool Initialized;

    public LoadoutComponent()
    {
        Slots = new List<ProtoId<CombatWeaponPrototype>>();
        Offhand = default;
        Unarmed = "Fists";
        Wielded = string.Empty;
        Current = -1;
        Counts = null;
        Thrown = null;
        Initialized = false;
    }
}
