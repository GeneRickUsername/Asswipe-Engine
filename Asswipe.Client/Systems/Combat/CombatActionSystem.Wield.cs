using Arch.Core;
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
public sealed partial class CombatActionSystem
{
    /// <summary>The weapon in hand (its combat weapon id), or null when bare-handed.</summary>
    public string? WieldedId(Entity e)
    {
        if (!e.Has<LoadoutComponent>()) return null;
        ref readonly var l = ref e.Get<LoadoutComponent>();
        if (l.Current >= 0 && l.Current < l.Slots.Count && !(l.Thrown?[l.Current] ?? false) && l.Slots[l.Current].IsValid)
            return l.Slots[l.Current].Id;
        return null;
    }

    /// <summary>Whether the fighter has a weapon in hand (not just fists).</summary>
    public bool IsArmed(Entity e) => WieldedId(e) != null;

    /// <summary>The weapons the fighter carries and can still draw: id, draw time (s), and ammunition left.</summary>
    public List<(string Id, float DrawSeconds, int Ammo)> CarriedWeapons(Entity e)
    {
        var carried = new List<(string, float, int)>();
        if (!e.Has<LoadoutComponent>()) return carried;
        ref readonly var l = ref e.Get<LoadoutComponent>();
        for (int i = 0; i < l.Slots.Count; i++)
        {
            if (l.Thrown != null && i < l.Thrown.Length && l.Thrown[i]) continue;
            if (!l.Slots[i].IsValid || Proto.TryIndex<CombatWeaponPrototype>(l.Slots[i].Id!) is not { } w) continue;
            carried.Add((w.ID, w.DrawTime, l.Counts != null && i < l.Counts.Length ? l.Counts[i] : 0));
        }
        return carried;
    }

    /// <summary>Asks the fighter to draw the carried weapon <paramref name="weaponId"/> (the swap runs when it can). False if not carried.</summary>
    public bool RequestDraw(Entity e, string weaponId)
    {
        if (!e.Has<LoadoutComponent>() || !e.Has<CombatActionComponent>()) return false;
        ref readonly var l = ref e.Get<LoadoutComponent>();
        for (int i = 0; i < l.Slots.Count; i++)
        {
            if (l.Slots[i].Id != weaponId) continue;
            if (l.Thrown != null && i < l.Thrown.Length && l.Thrown[i]) continue;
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
        var at = BodyPosition(e, e.Get<TransformComponent>());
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

    /// <summary>Adds a weapon to what the fighter carries (a full magazine / all copies).</summary>
    public void CarryWeapon(Entity e, string weaponId)
    {
        if (!e.Has<LoadoutComponent>() || Proto.TryIndex<CombatWeaponPrototype>(weaponId) is not { } w) return;
        ref var l = ref e.Get<LoadoutComponent>();
        l.Slots.Add(weaponId);
        if (!l.Initialized) return;
        int n = w.Kind == WeaponKind.Firearm ? w.MagazineSize : w.Count > 0 ? w.Count : w.Kind == WeaponKind.Bow ? 20 : 1;
        Array.Resize(ref l.Counts, l.Slots.Count);
        Array.Resize(ref l.Thrown, l.Slots.Count);
        l.Counts![^1] = n;
    }

    /// <summary>
    /// Interacts with an item on the floor: within <see cref="PickupReach"/> and with a free hand (two for a two-handed
    /// weapon) it is taken in hand and leaves the floor; a weapon item is carried and drawn as well. Further away, or with
    /// the hands full, nothing happens (the caller walks closer or lets something go). True when it was taken.
    /// </summary>
    public bool TryPickUp(Entity e, Entity item)
    {
        if (!SkeletonHierarchy.IsAlive(item) || !item.Has<FloorItemComponent>()) return false;
        if ((item.Get<TransformComponent>().Position - BodyPosition(e, e.Get<TransformComponent>())).Length > PickupReach) return false;
        string? id = item.Has<WeaponItemComponent>() ? item.Get<WeaponItemComponent>().Weapon : null;
        if (id != null && Proto.TryIndex<CombatWeaponPrototype>(id) == null) return false;
        if (!Grab(e, item)) return false;
        item.Remove<FloorItemComponent>();
        if (id == null) return true;
        CarryWeapon(e, id);
        RequestDraw(e, id);
        return true;
    }
}
