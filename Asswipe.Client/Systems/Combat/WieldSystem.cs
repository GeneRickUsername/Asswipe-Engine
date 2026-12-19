using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// What a fighter wields and carries, by weapon id. Everything outside the combat and holster systems asks and tells through
/// this (the AI, the item menu, the console, the animation), never through the loadout's slot numbers, which are an internal
/// detail on their way out: weapons are drawn by naming them, and stowed by dropping what is in hand.
/// </summary>
public sealed class WieldSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;

    /// <summary>The weapon in hand (its combat weapon id), or null when bare-handed.</summary>
    public string? WieldedId(Entity e)
    {
        if (!e.Has<HandsComponent>()) return null;
        ref readonly var l = ref e.Get<HandsComponent>();
        if (l.Current >= 0 && l.Current < l.Count && !l.ThrownAt(l.Current) && l.IdAt(l.Current) != null)
            return l.IdAt(l.Current);
        return null;
    }

    /// <summary>Whether the fighter has a weapon in hand (not just fists).</summary>
    public bool IsArmed(Entity e) => WieldedId(e) != null;

    /// <summary>The weapons the fighter carries and can still draw: id, draw time (s), and ammunition left.</summary>
    public List<(string Id, float DrawSeconds, int Ammo)> CarriedWeapons(Entity e)
    {
        var carried = new List<(string, float, int)>();
        if (!e.Has<HandsComponent>()) return carried;
        ref readonly var l = ref e.Get<HandsComponent>();
        for (int i = 0; i < l.Count; i++)
        {
            if (l.ThrownAt(i)) continue;
            if (l.IdAt(i) == null || Proto.TryIndex<CombatWeaponPrototype>(l.IdAt(i)!) is not { } w) continue;
            carried.Add((w.ID, w.DrawTime, l.AmmoAt(i)));
        }
        return carried;
    }

    /// <summary>Asks the fighter to draw the carried weapon <paramref name="weaponId"/> (the swap runs when it can). False if not carried.</summary>
    public bool RequestDraw(Entity e, string weaponId)
    {
        if (!e.Has<HandsComponent>() || !e.Has<CombatActionComponent>()) return false;
        ref readonly var l = ref e.Get<HandsComponent>();
        for (int i = 0; i < l.Count; i++)
        {
            if (l.IdAt(i) != weaponId) continue;
            if (l.ThrownAt(i)) continue;
            e.Get<CombatActionComponent>().Intent.SwapTo = i;
            return true;
        }
        return false;
    }

    /// <summary>Asks the fighter to put away what is in hand.</summary>
    public void RequestStow(Entity e)
    {
        if (e.Has<CombatActionComponent>()) e.Get<CombatActionComponent>().Intent.SwapTo = -1;
    }

    /// <summary>How close a character must be to a floor item to take it (metres).</summary>
    public const float PickupReach = 1.2f;

    private static readonly QueryDescription FloorWeapons = new QueryDescription().WithAll<FloorItemComponent, WeaponItemComponent, TransformComponent>();

    /// <summary>The nearest weapon lying on the floor within <paramref name="maxDistance"/> of the fighter, and how far it is.</summary>
    public bool NearestFloorWeapon(Entity e, double maxDistance, out Entity item, out double distance)
    {
        var at = CombatActionSystem.BodyPosition(e, e.Get<TransformComponent>());
        Entity found = Entity.Null;
        double best = maxDistance;
        Core.World.Query(in FloorWeapons, (Entity it, ref TransformComponent t) =>
        {
            double d = (t.Position - at).Length;
            if (d < best) { best = d; found = it; }
        });
        item = found;
        distance = best;
        return found != Entity.Null;
    }

    /// <summary>Adds a weapon to what the fighter carries (a full magazine / all copies): <paramref name="item"/> if given (a picked-up
    /// item), else a new item entity.</summary>
    public void CarryWeapon(Entity e, string weaponId, Entity item = default)
    {
        if (!e.Has<HandsComponent>() || Proto.TryIndex<CombatWeaponPrototype>(weaponId) is not { } w) return;
        ref var l = ref e.Get<HandsComponent>();
        EnsureItems(ref l);
        if (item == Entity.Null || !SkeletonHierarchy.IsAlive(item) || !item.Has<WeaponItemComponent>())
        {
            item = SpawnEntity();
            AddComponent(item, new WeaponItemComponent { Weapon = weaponId });
        }
        item.Get<WeaponItemComponent>().Ammo = StartingAmmo(w);
        l.AddItem(item);
    }

    /// <summary>
    /// Interacts with an item on the floor: within <see cref="PickupReach"/> and with a free hand (two for a two-handed
    /// weapon) it is taken in hand and leaves the floor; a weapon item is carried and drawn as well. Further away, or with
    /// the hands full, nothing happens (the caller walks closer or lets something go). True when it was taken.
    /// </summary>
    public bool TryPickUp(Entity e, Entity item)
    {
        if (!SkeletonHierarchy.IsAlive(item) || !item.Has<FloorItemComponent>()) return false;
        if ((item.Get<TransformComponent>().Position - CombatActionSystem.BodyPosition(e, e.Get<TransformComponent>())).Length > PickupReach) return false;
        string? id = item.Has<WeaponItemComponent>() ? item.Get<WeaponItemComponent>().Weapon : null;
        if (id != null && Proto.TryIndex<CombatWeaponPrototype>(id) == null) return false;
        if (!TakeIntoHand(e, item)) return false;
        item.Remove<FloorItemComponent>();
        return true;
    }

    /// <summary>Takes an item into the hands (a free hand, two for a two-handed weapon); a weapon item is carried and drawn too.</summary>
    public bool TakeIntoHand(Entity e, Entity item)
    {
        string? id = item.Has<WeaponItemComponent>() ? item.Get<WeaponItemComponent>().Weapon : null;
        if (id != null && Proto.TryIndex<CombatWeaponPrototype>(id) == null) return false;
        if (!_hands.Grab(e, item)) return false;
        if (id == null) return true;
        CarryWeapon(e, id, item);
        RequestDraw(e, id);
        return true;
    }

    /// <summary>Rounds / copies a weapon starts with.</summary>
    /// <summary>Magazine / bow quiver size fallbacks when the weapon prototype names no count.</summary>
    public const int DefaultBowAmmo = 20, DefaultAmmo = 1;
    public static int StartingAmmo(CombatWeaponPrototype? w) =>
        w == null ? 0 : w.Kind == WeaponKind.Firearm ? w.MagazineSize : w.Count > 0 ? w.Count : w.Kind == WeaponKind.Bow ? DefaultBowAmmo : DefaultAmmo;

    /// <summary>Turns the weapons a prototype authored (<c>slots: [Sword]</c>) into item entities, each carrying its own ammunition.</summary>
    public void EnsureItems(ref HandsComponent l)
    {
        if (l.Carry.Count == 0) { l.Carried ??= new List<Entity>(); return; }
        l.Carried ??= new List<Entity>();
        foreach (var slot in l.Carry)
        {
            string id = slot.Id ?? string.Empty;
            var item = SpawnEntity();
            AddComponent(item, new WeaponItemComponent { Weapon = id, Ammo = StartingAmmo(Proto.TryIndex<CombatWeaponPrototype>(id)) });
            l.Carried.Add(item);
        }
        l.Carry.Clear();
    }
}
