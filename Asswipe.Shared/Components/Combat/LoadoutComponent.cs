using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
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
    /// <summary>The item entity behind each slot (made as needed, kept in step with <see cref="Slots"/>). Ammunition left and
    /// whether the weapon was thrown away live on the item (<see cref="WeaponItemComponent"/>).</summary>
    [YamlIgnore] public List<Entity>? Items;
    [YamlIgnore] public bool Initialized;

    public LoadoutComponent()
    {
        Slots = new List<ProtoId<CombatWeaponPrototype>>();
        Offhand = default;
        Unarmed = "Fists";
        Wielded = string.Empty;
        Current = -1;
        Items = null;
        Initialized = false;
    }

    /// <summary>The item behind a slot, or null when it has none yet.</summary>
    public readonly Entity? ItemAt(int i) =>
        Items != null && i >= 0 && i < Items.Count && SkeletonHierarchy.IsAlive(Items[i]) && Items[i].Has<WeaponItemComponent>() ? Items[i] : null;

    /// <summary>Rounds in the magazine / copies left in a slot.</summary>
    public readonly int AmmoAt(int i) => ItemAt(i) is { } it ? it.Get<WeaponItemComponent>().Ammo : 0;
    /// <summary>Whether the slot's weapon was thrown away.</summary>
    public readonly bool ThrownAt(int i) => ItemAt(i) is { } it && it.Get<WeaponItemComponent>().Thrown;
    public readonly void SetAmmo(int i, int n) { if (ItemAt(i) is { } it) it.Get<WeaponItemComponent>().Ammo = n; }
    public readonly void SetThrown(int i, bool thrown) { if (ItemAt(i) is { } it) it.Get<WeaponItemComponent>().Thrown = thrown; }

    // The carried weapons by id, behind one small surface (callers never touch the slot list itself).
    public readonly int Count => Slots.Count;
    public readonly string? IdAt(int i) => i >= 0 && i < Slots.Count && Slots[i].IsValid ? Slots[i].Id : null;
    public readonly int IndexOf(string id) => Slots.FindIndex(s => s.Id == id);
    public readonly IEnumerable<string?> Ids() => Slots.Select(s => s.Id);
    public void Add(string id) => Slots.Add(id);
    public void RemoveAt(int i) => Slots.RemoveAt(i);
    public void SetAt(int i, string id) => Slots[i] = id;
    public void Clear() => Slots = new List<ProtoId<CombatWeaponPrototype>>();
    public void SetOnly(string id) => Slots = new List<ProtoId<CombatWeaponPrototype>> { id };
}
