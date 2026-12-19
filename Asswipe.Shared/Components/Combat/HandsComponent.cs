using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// The hands of a body: the two hand bone entities and the item entity each one holds (<see cref="Entity.Null"/> = empty).
/// A hand holds any item. One with a weapon component fights with that weapon's own data; anything else it holds counts as
/// an improvised weapon. A two-handed weapon holds both hands. Filled in on first use (the hand bones are looked up by name).
/// </summary>
public struct HandsComponent : IComponent
{
    [YamlIgnore] public Entity LeftHand;
    [YamlIgnore] public Entity RightHand;
    [YamlIgnore] public Entity HeldLeft;
    [YamlIgnore] public Entity HeldRight;
    /// <summary>The item the fighter fights with (the weapon in hand), held in the hand or hands it needs.</summary>
    [YamlIgnore] public Entity Wielded;
    /// <summary>Which hand is active: it takes what is grabbed first.</summary>
    [YamlIgnore] public bool ActiveLeft;
    [YamlIgnore] public bool Resolved;
    /// <summary>The hand bones' names on this body (authored on <c>- type: Hands</c>; null = the Rigify names below).</summary>
    public string? LeftHandBone, RightHandBone;
    public const string DefaultLeftBone = "hand.L", DefaultRightBone = "hand.R";
    /// <summary>Weapon used with an empty hand (fists, claws). Authored on the body (<c>- type: Hands</c>).</summary>
    public ProtoId<CombatWeaponPrototype> Unarmed;
    /// <summary>A shield carried on the off arm, guarding alongside one-handed weapons (empty = none).</summary>
    public ProtoId<CombatWeaponPrototype> Offhand;

    /// <summary>The body's empty-hand weapon (Fists unless its hands say otherwise).</summary>
    public static ProtoId<CombatWeaponPrototype> UnarmedOf(Entity e) =>
        e.Has<HandsComponent>() ? e.Get<HandsComponent>().Unarmed : (ProtoId<CombatWeaponPrototype>)"Fists";

    /// <summary>Whether the wielded one-handed weapon is held in the left hand alone (a lefty: its animations mirror).</summary>
    public static bool WieldsLeft(Entity e)
    {
        if (!e.Has<HandsComponent>()) return false;
        ref var h = ref e.Get<HandsComponent>();
        return h.Wielded != Entity.Null && h.HeldLeft == h.Wielded && h.HeldRight != h.Wielded;
    }

    /// <summary>Whether the body's animations (guards, strikes) mirror: a one-handed weapon in the left hand alone, or, bare-handed,
    /// the left hand being the active one (switch hand).</summary>
    public static bool LeadsLeft(Entity e)
    {
        if (!e.Has<HandsComponent>()) return false;
        ref var h = ref e.Get<HandsComponent>();
        return h.Wielded == Entity.Null ? h.ActiveLeft : WieldsLeft(e);
    }

    /// <summary>The hand bone a weapon's hand name means on this body: hand.R becomes hand.L (and back) for a lefty.</summary>
    public static string HandBoneOf(Entity e, string bone) =>
        !WieldsLeft(e) ? bone : bone == "hand.R" ? "hand.L" : bone == "hand.L" ? "hand.R" : bone;

    /// <summary>The shield on the body's off arm (invalid when it has none).</summary>
    public static ProtoId<CombatWeaponPrototype> OffhandOf(Entity e) =>
        e.Has<HandsComponent>() ? e.Get<HandsComponent>().Offhand : default;


    // What the body carries (weapons on the belt, back, in hand): item entities, with the weapon ids authored in a prototype.
    /// <summary>Weapons the prototype authors the body as carrying (<c>carry: [Sword]</c>); turned into items on the first frame.</summary>
    public List<ProtoId<CombatWeaponPrototype>> Carry;
    /// <summary>The carried weapon in hand at spawn (an id; empty = bare-handed).</summary>
    public string Wield;
    /// <summary>Which carried weapon is wielded (-1 = bare-handed).</summary>
    [YamlIgnore] public int Current;
    /// <summary>The item entity behind each carried weapon. Ammunition left and whether it was thrown live on the item.</summary>
    [YamlIgnore] public List<Entity>? Carried;
    [YamlIgnore] public bool Initialized;

    public HandsComponent()
    {
        LeftHand = Entity.Null; RightHand = Entity.Null;
        HeldLeft = Entity.Null; HeldRight = Entity.Null; Wielded = Entity.Null;
        Resolved = false;
        Unarmed = "Fists";
        Offhand = default;
        Carry = new List<ProtoId<CombatWeaponPrototype>>();
        Wield = string.Empty;
        Current = -1;
        Carried = null;
        Initialized = false;
    }

    /// <summary>The item behind a slot, or null when it has none yet.</summary>
    public readonly Entity? ItemAt(int i) =>
        Carried != null && i >= 0 && i < Carried.Count && SkeletonHierarchy.IsAlive(Carried[i]) && Carried[i].Has<WeaponItemComponent>() ? Carried[i] : null;

    /// <summary>Rounds in the magazine / copies left in a slot.</summary>
    public readonly int AmmoAt(int i) => ItemAt(i) is { } it ? it.Get<WeaponItemComponent>().Ammo : 0;
    /// <summary>Whether the slot's weapon was thrown away.</summary>
    public readonly bool ThrownAt(int i) => ItemAt(i) is { } it && it.Get<WeaponItemComponent>().Thrown;
    public readonly void SetAmmo(int i, int n) { if (ItemAt(i) is { } it) it.Get<WeaponItemComponent>().Ammo = n; }
    public readonly void SetThrown(int i, bool thrown) { if (ItemAt(i) is { } it) it.Get<WeaponItemComponent>().Thrown = thrown; }

    // The carried weapons are the item entities in Carried. Carry is only what a prototype authors (`slots: [Sword]`); the combat
    // system turns it into items on a fighter's first frame and empties it. Callers use this surface, never the lists.
    public readonly int Count => Carried?.Count ?? Carry.Count;

    /// <summary>The weapon id of what is carried at <paramref name="i"/> (null when there is none).</summary>
    public readonly string? IdAt(int i)
    {
        if (Carried == null) return i >= 0 && i < Carry.Count && Carry[i].IsValid ? Carry[i].Id : null;
        return ItemAt(i) is { } it ? it.Get<WeaponItemComponent>().Weapon : null;
    }

    public readonly int IndexOf(string id)
    {
        for (int i = 0; i < Count; i++) if (IdAt(i) == id) return i;
        return -1;
    }

    public readonly IEnumerable<string?> Ids() { for (int i = 0; i < Count; i++) yield return IdAt(i); }

    /// <summary>Carries an item entity (a weapon item).</summary>
    public void AddItem(Entity item) { Carried ??= new List<Entity>(); Carried.Add(item); }

    /// <summary>Authors a carried weapon by id (before the combat system has made its items).</summary>
    public void Add(string id) => Carry.Add(id);

    public void RemoveAt(int i) { if (Carried != null) { if (i >= 0 && i < Carried.Count) Carried.RemoveAt(i); } else Carry.RemoveAt(i); }

    /// <summary>Forgets everything carried (the items are left to whoever made them).</summary>
    public void Clear() { Carry = new List<ProtoId<CombatWeaponPrototype>>(); Carried = null; }

    public void SetOnly(string id) { Clear(); Carry.Add(id); }

}
