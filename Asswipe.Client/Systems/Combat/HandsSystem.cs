using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The hands: what each hand of a body holds. A hand holds any item entity; one with a weapon component (<c>WeaponItem</c>)
/// fights with that weapon's data, anything else is an improvised weapon. A two-handed weapon takes both hands.
/// </summary>
public sealed class HandsSystem : EntitySystem
{
    private readonly Dictionary<string, Entity> _handBones = new(StringComparer.Ordinal);

    /// <summary>Adds the body's hands and links them to the hand bones on first use; clears hands whose item is gone.</summary>
    public void EnsureHands(Entity e)
    {
        if (!e.Has<HandsComponent>()) AddComponent(e, new HandsComponent());
        ref var h = ref e.Get<HandsComponent>();
        if (!h.Resolved)
        {
            SkeletonHierarchy.BuildBoneNameMap(e, _handBones);
            if (_handBones.TryGetValue(h.LeftHandBone ?? HandsComponent.DefaultLeftBone, out var l)) h.LeftHand = l;
            if (_handBones.TryGetValue(h.RightHandBone ?? HandsComponent.DefaultRightBone, out var r)) h.RightHand = r;
            h.Resolved = true;
        }
        // Whatever was held and has since been destroyed leaves the hand empty.
        if (h.HeldLeft != Entity.Null && !SkeletonHierarchy.IsAlive(h.HeldLeft)) h.HeldLeft = Entity.Null;
        if (h.HeldRight != Entity.Null && !SkeletonHierarchy.IsAlive(h.HeldRight)) h.HeldRight = Entity.Null;
    }

    /// <summary>How many hands hold nothing (0 to 2).</summary>
    public int FreeHands(Entity e)
    {
        EnsureHands(e);
        ref var h = ref e.Get<HandsComponent>();
        return (h.HeldLeft == Entity.Null ? 1 : 0) + (h.HeldRight == Entity.Null ? 1 : 0);
    }

    /// <summary>The item a hand holds (left or right), or Entity.Null.</summary>
    public Entity HeldIn(Entity e, bool left)
    {
        EnsureHands(e);
        ref var h = ref e.Get<HandsComponent>();
        return left ? h.HeldLeft : h.HeldRight;
    }

    /// <summary>Whether an item fights as an improvised weapon: it has no weapon component of its own.</summary>
    public static bool IsImprovised(Entity item) => SkeletonHierarchy.IsAlive(item) && !item.Has<WeaponItemComponent>();

    /// <summary>Hands an item needs: two for a two-handed weapon, one for anything else.</summary>
    private int HandsNeeded(Entity item) =>
        item.Has<WeaponItemComponent>() && Proto.TryIndex<CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon) is { TwoHanded: true } ? 2 : 1;

    /// <summary>Switches which hand is active; true when it is now the left.</summary>
    public bool SwitchHand(Entity e)
    {
        EnsureHands(e);
        ref var h = ref e.Get<HandsComponent>();
        h.ActiveLeft = !h.ActiveLeft;
        return h.ActiveLeft;
    }

    /// <summary>Takes an item in hand (the active hand first); false when there are not enough free hands.</summary>
    public bool Grab(Entity e, Entity item)
    {
        if (!SkeletonHierarchy.IsAlive(item)) return false;
        EnsureHands(e);
        ref var h = ref e.Get<HandsComponent>();
        if (h.HeldLeft == item || h.HeldRight == item) return true;
        int need = HandsNeeded(item);
        if (FreeHands(e) < need) return false;
        if (need == 2) { h.HeldLeft = item; h.HeldRight = item; }
        else if (h.ActiveLeft ? h.HeldLeft == Entity.Null : h.HeldRight != Entity.Null && h.HeldLeft == Entity.Null) h.HeldLeft = item;
        else if (h.HeldRight == Entity.Null) h.HeldRight = item;
        else h.HeldLeft = item;
        return true;
    }

    /// <summary>Lets go of an item (it stays where it is held until the caller moves it); false when it was not in hand.</summary>
    public bool LetGo(Entity e, Entity item)
    {
        EnsureHands(e);
        ref var h = ref e.Get<HandsComponent>();
        bool had = false;
        if (h.HeldLeft == item) { h.HeldLeft = Entity.Null; had = true; }
        if (h.HeldRight == item) { h.HeldRight = Entity.Null; had = true; }
        return had;
    }

    /// <summary>
    /// Keeps the hands in step with what the fighter wields: the weapon in hand is an item held in the hand (both for a
    /// two-handed weapon). An item already in hand for that weapon (one just picked up) is adopted; otherwise one is made.
    /// What was wielded before is let go (an item made here is removed; a picked-up one stays with the fighter).
    /// </summary>
    public void SyncWielded(Entity e, string? id)
    {
        EnsureHands(e);
        ref var h = ref e.Get<HandsComponent>();
        if (h.Wielded != Entity.Null && SkeletonHierarchy.IsAlive(h.Wielded)
            && h.Wielded.Has<WeaponItemComponent>() && h.Wielded.Get<WeaponItemComponent>().Weapon == id) return;
        if (h.Wielded != Entity.Null && SkeletonHierarchy.IsAlive(h.Wielded))
        {
            LetGo(e, h.Wielded);
            if (_madeWielded.Remove(h.Wielded)) DespawnEntity(h.Wielded);
        }
        h.Wielded = Entity.Null;
        if (id == null) return;
        Entity held = Entity.Null;
        if (h.HeldRight != Entity.Null && h.HeldRight.Has<WeaponItemComponent>() && h.HeldRight.Get<WeaponItemComponent>().Weapon == id) held = h.HeldRight;
        else if (h.HeldLeft != Entity.Null && h.HeldLeft.Has<WeaponItemComponent>() && h.HeldLeft.Get<WeaponItemComponent>().Weapon == id) held = h.HeldLeft;
        if (held == Entity.Null)
        {
            // The slot's own item goes in hand (its ammunition stays with it); a fighter without a slot item gets a plain one.
            ref readonly var l = ref e.Get<HandsComponent>();
            if (l.ItemAt(l.Current) is { } slotItem) held = slotItem;
            else { held = SpawnEntity(); AddComponent(held, new WeaponItemComponent { Weapon = id }); _madeWielded.Add(held); }
            if (!Grab(e, held)) { if (_madeWielded.Remove(held)) DespawnEntity(held); return; }
        }
        e.Get<HandsComponent>().Wielded = held;
    }

    private readonly HashSet<Entity> _madeWielded = new();

    /// <summary>Takes an item away from a fighter: out of the hands, no longer wielded or carried (the wielded weapon becomes bare hands).</summary>
    public void Release(Entity e, Entity item)
    {
        EnsureHands(e);
        ref var h = ref e.Get<HandsComponent>();
        LetGo(e, item);
        if (h.Wielded == item) h.Wielded = Entity.Null;
        _madeWielded.Remove(item);
        if (h.Carried != null)
        {
            int index = h.Carried.IndexOf(item);
            if (index >= 0)
            {
                h.Carried.RemoveAt(index);
                if (h.Current == index) h.Current = -1;
                else if (h.Current > index) h.Current--;
            }
        }
    }

    /// <summary>The item to take off a fighter: what they wield, else the first thing they carry (invalid: nothing).</summary>
    public Entity StealableOf(Entity e)
    {
        if (!e.Has<HandsComponent>()) return Entity.Null;
        ref var h = ref e.Get<HandsComponent>();
        if (h.Wielded != Entity.Null && SkeletonHierarchy.IsAlive(h.Wielded)) return h.Wielded;
        if (h.Carried != null)
            foreach (var it in h.Carried) if (SkeletonHierarchy.IsAlive(it)) return it;
        return Entity.Null;
    }

    /// <summary>
    /// Drops what the active hand holds (else the other hand) on the floor at <paramref name="at"/>: the item leaves the
    /// hand, stops being carried and lies there as a floor item to be taken again. False when both hands are empty.
    /// </summary>
    public bool DropHeld(Entity e, Silk.NET.Maths.Vector3D<double> at)
    {
        EnsureHands(e);
        ref var h = ref e.Get<HandsComponent>();
        Entity item = h.ActiveLeft ? h.HeldLeft : h.HeldRight;
        if (item == Entity.Null) item = h.ActiveLeft ? h.HeldRight : h.HeldLeft;
        if (item == Entity.Null || !SkeletonHierarchy.IsAlive(item)) return false;
        Release(e, item);
        if (!item.Has<TransformComponent>()) AddComponent(item, new TransformComponent());
        item.Get<TransformComponent>().Position = at;
        if (!item.Has<FloorItemComponent>()) AddComponent(item, new FloorItemComponent());
        return true;
    }
}
