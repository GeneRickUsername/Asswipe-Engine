using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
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
}
