using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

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

    /// <summary>Zero-allocation check for whether the fighter carries any undropped/unthrown weapon.</summary>
    public bool HasCarriedWeapon(Entity e)
    {
        var l = new WeaponView(e);
        for (int i = 0; i < l.Count; i++)
        {
            if (l.ThrownAt(i)) continue;
            var id = l.IdAt(i);
            if (id != null && Proto.TryIndex<CombatWeaponPrototype>(id) != null && l.ItemAt(i) != null)
                return true;
        }
        return false;
    }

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
    private readonly HashSet<Entity> _storedScratch = new();
    private readonly List<(Entity Item, Vector3D<double> Pos)> _looseFloorWeapons = new();
    private bool _inFloorWeaponBatch;
    private bool _floorWeaponsBuilt;

    /// <summary>
    /// Begins a single-frame batch (used by <see cref="Asswipe.Client.Systems.AI.AiSystem"/>) so loose floor weapons
    /// are scanned at most once per frame across all AI instead of O(AI × FloorWeapons × Bags/Containers).
    /// </summary>
    public void BeginFloorWeaponBatch()
    {
        _inFloorWeaponBatch = true;
        _floorWeaponsBuilt = false;
    }

    public void EndFloorWeaponBatch()
    {
        _inFloorWeaponBatch = false;
        _floorWeaponsBuilt = false;
    }

    private void BuildLooseFloorWeapons()
    {
        _looseFloorWeapons.Clear();
        _reach.CollectStoredItems(_storedScratch);
        Core.World.Query(in FloorWeapons, (Entity it, ref TransformComponent t) =>
        {
            if (_reach.Loose(it, _storedScratch))
                _looseFloorWeapons.Add((it, t.Position));
        });
        _floorWeaponsBuilt = true;
    }

    /// <summary>The nearest weapon lying on the floor within <paramref name="maxDistance"/> of the fighter, and how far it is.</summary>
    public bool NearestFloorWeapon(Entity e, double maxDistance, out Entity item, out double distance)
    {
        var at = CombatActionSystem.BodyPosition(e, e.Get<TransformComponent>());
        Entity found = Entity.Null;
        double bestSq = maxDistance * maxDistance;

        if (_inFloorWeaponBatch)
        {
            if (!_floorWeaponsBuilt) BuildLooseFloorWeapons();
            for (int i = 0; i < _looseFloorWeapons.Count; i++)
            {
                var (it, pos) = _looseFloorWeapons[i];
                double dSq = (pos - at).LengthSquared;
                if (dSq >= bestSq || !SkeletonHierarchy.IsAlive(it)) continue;
                bestSq = dSq;
                found = it;
            }
            item = found;
            distance = found != Entity.Null ? Math.Sqrt(bestSq) : maxDistance;
            return found != Entity.Null;
        }

        bool storedBuilt = false;
        Core.World.Query(in FloorWeapons, (Entity it, ref TransformComponent t) =>
        {
            double dSq = (t.Position - at).LengthSquared;
            if (dSq >= bestSq) return;
            if (!storedBuilt) { _reach.CollectStoredItems(_storedScratch); storedBuilt = true; }
            if (!_reach.Loose(it, _storedScratch)) return;
            bestSq = dSq;
            found = it;
        });
        item = found;
        distance = found != Entity.Null ? Math.Sqrt(bestSq) : maxDistance;
        return found != Entity.Null;
    }

    public bool GiveWeapon(Entity e, string weaponId) => _grips.Give(e, weaponId);

    [Dependency] private WeaponGripSystem _grips = default!;

    public bool TryPickUp(Entity e, Entity item)
    {
        if (!_reach.Grab(e, item)) return false;
        // Remove picked-up weapon from the per-frame batch cache immediately so another AI doesn't target it this tick.
        if (_floorWeaponsBuilt)
        {
            for (int i = 0; i < _looseFloorWeapons.Count; i++)
            {
                if (_looseFloorWeapons[i].Item != item) continue;
                _looseFloorWeapons.RemoveAt(i);
                break;
            }
        }
        return true;
    }
}
