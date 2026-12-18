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

    // The carried weapons are the item entities in Items. Slots is only what a prototype authors (`slots: [Sword]`); the combat
    // system turns it into items on a fighter's first frame and empties it. Callers use this surface, never the lists.
    public readonly int Count => Items?.Count ?? Slots.Count;

    /// <summary>The weapon id of what is carried at <paramref name="i"/> (null when there is none).</summary>
    public readonly string? IdAt(int i)
    {
        if (Items == null) return i >= 0 && i < Slots.Count && Slots[i].IsValid ? Slots[i].Id : null;
        return ItemAt(i) is { } it ? it.Get<WeaponItemComponent>().Weapon : null;
    }

    public readonly int IndexOf(string id)
    {
        for (int i = 0; i < Count; i++) if (IdAt(i) == id) return i;
        return -1;
    }

    public readonly IEnumerable<string?> Ids() { for (int i = 0; i < Count; i++) yield return IdAt(i); }

    /// <summary>Carries an item entity (a weapon item).</summary>
    public void AddItem(Entity item) { Items ??= new List<Entity>(); Items.Add(item); }

    /// <summary>Authors a carried weapon by id (before the combat system has made its items).</summary>
    public void Add(string id) => Slots.Add(id);

    public void RemoveAt(int i) { if (Items != null) { if (i >= 0 && i < Items.Count) Items.RemoveAt(i); } else Slots.RemoveAt(i); }

    /// <summary>Forgets everything carried (the items are left to whoever made them).</summary>
    public void Clear() { Slots = new List<ProtoId<CombatWeaponPrototype>>(); Items = null; }

    public void SetOnly(string id) { Clear(); Slots.Add(id); }
}
