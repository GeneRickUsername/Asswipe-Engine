using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Weapon queries and commands shared by player controls, AI and the console.</summary>
public sealed class WieldSystem : EntitySystem
{
    [Dependency] private Asswipe.Client.Systems.Hands.HandReachSystem _reach = default!;

    /// <summary>The weapon in hand (its combat weapon id), or null when bare-handed.</summary>
    public string? WieldedId(Entity e)
    {
        var item = new WeaponView(e).Held;
        return item != Entity.Null ? item.Get<WeaponItemComponent>().Weapon : null;
    }

    internal static float HandlingSeconds(Entity item, CombatWeaponPrototype? weapon, float fallback) =>
        item.Has<ItemComponent>() ? Asswipe.Shared.Items.ItemRules.HandlingSeconds(item.Get<ItemComponent>().Size)
            : weapon?.DrawTime ?? fallback;

    public bool IsArmed(Entity e) => WieldedId(e) != null;

    /// <summary>The weapons the fighter carries and can still draw: id, draw time (s), and ammunition left.</summary>
    public List<(string Id, float DrawSeconds, int Ammo)> CarriedWeapons(Entity e)
    {
        var carried = new List<(string, float, int)>();
        var l = new WeaponView(e);
        for (int i = 0; i < l.Count; i++)
        {
            if (l.ThrownAt(i)) continue;
            if (l.IdAt(i) == null || Proto.TryIndex<CombatWeaponPrototype>(l.IdAt(i)!) is not { } w) continue;
            if (l.ItemAt(i) is { } item)
                carried.Add((w.ID, HandlingSeconds(item, w, w.DrawTime), l.AmmoAt(i)));
        }
        return carried;
    }

    /// <summary>Asks the fighter to draw the carried weapon <paramref name="weaponId"/> (the swap runs when it can). False if not carried.</summary>
    public bool RequestDraw(Entity e, string weaponId)
    {
        if (!e.Has<NaturalWeaponsComponent>() || !e.Has<CombatActionComponent>()) return false;
        var l = new WeaponView(e);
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

    private static readonly QueryDescription FloorWeapons = new QueryDescription().WithAll<FloorItemComponent, WeaponItemComponent, TransformComponent>();

    /// <summary>The nearest weapon lying on the floor within <paramref name="maxDistance"/> of the fighter, and how far it is.</summary>
    public bool NearestFloorWeapon(Entity e, double maxDistance, out Entity item, out double distance)
    {
        var at = CombatActionSystem.BodyPosition(e, e.Get<TransformComponent>());
        Entity found = Entity.Null;
        double best = maxDistance;
        Core.World.Query(in FloorWeapons, (Entity it, ref TransformComponent t) =>
        {
            if (!_reach.Loose(it)) return;
            double d = (t.Position - at).Length;
            if (d < best) { best = d; found = it; }
        });
        item = found;
        distance = best;
        return found != Entity.Null;
    }

    public bool GiveWeapon(Entity e, string weaponId) => _grips.Give(e, weaponId);

    [Dependency] private WeaponGripSystem _grips = default!;

    public bool TryPickUp(Entity e, Entity item) => _reach.Grab(e, item);

    /// <summary>Magazine / bow quiver size fallbacks when the weapon prototype names no count.</summary>
    public const int DefaultBowAmmo = 20, DefaultAmmo = 1;
    public static int StartingAmmo(CombatWeaponPrototype? w) =>
        w == null ? 0 : w.Kind == WeaponKind.Firearm ? w.MagazineSize : w.Count > 0 ? w.Count : w.Kind == WeaponKind.Bow ? DefaultBowAmmo : DefaultAmmo;

}
