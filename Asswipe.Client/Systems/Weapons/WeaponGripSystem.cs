using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

public sealed class WeaponGripSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;

    public static bool IsImprovised(Entity item) => SkeletonHierarchy.IsAlive(item) && !item.Has<WeaponItemComponent>();

    [Event]
    public void OnRequirement(Entity<WeaponItemComponent> item, ref GripRequirementEvent ev)
    {
        if (Proto.TryIndex<CombatWeaponPrototype>(item.Comp.Weapon) is { TwoHanded: true })
            ev.Count = Math.Max(ev.Count, 2);
    }

    [Event]
    public void CheckWeapon(Entity owner, ref AttemptPickupEvent ev)
    {
        if (ev.Cancelled) return;
        if (ev.Item.Has<WeaponItemComponent>() && Proto.TryIndex<CombatWeaponPrototype>(ev.Item.Get<WeaponItemComponent>().Weapon) == null)
            ev.Cancelled = true;
    }

    private string ResolveWeaponId(string id)
    {
        if (Proto.TryIndex<CombatWeaponPrototype>(id) != null) return id;
        if (id.EndsWith("Item", StringComparison.Ordinal))
        {
            string trimmed = id[..^4];
            if (Proto.TryIndex<CombatWeaponPrototype>(trimmed) != null) return trimmed;
        }
        return id;
    }

    public bool Give(Entity owner, string id)
    {
        id = ResolveWeaponId(id);
        if (Proto.TryIndex<CombatWeaponPrototype>(id) is not { } weapon) return false;
        var item = ItemFactory.SpawnWeapon(Proto, Core.World, weapon, 0);
        if (_hands.Grip(owner, item, HandsSystem.SelectFree(owner, item))) return true;
        DespawnEntity(item);
        return false;
    }

    /// <summary>Spawns a weapon directly into a matching holster slot so an AI soldier visibly unholsters it when spotting enemies.</summary>
    public bool GiveHolstered(Entity owner, string id)
    {
        id = ResolveWeaponId(id);
        if (Proto.TryIndex<CombatWeaponPrototype>(id) is not { } weapon) return false;
        if (owner.Has<HolsterComponent>())
        {
            var slot = Destination(owner.Get<HolsterComponent>().Slots, weapon, null);
            if (slot != null)
            {
                var item = ItemFactory.SpawnWeapon(Proto, Core.World, weapon, 0);
                slot.Storage.Item = item;
                return true;
            }
        }
        return Give(owner, id);
    }

    public void Start(Entity owner)
    {
        // A server's bodies get their weapon from the server.
        if (!owner.Has<StartingWeaponComponent>() || owner.Has<NetworkIdComponent>() || HandsSystem.All(owner).Length == 0) return;
        var id = owner.Get<StartingWeaponComponent>().Weapon;
        RemoveComponent<StartingWeaponComponent>(owner);
        // AI with DrawWeapons start holstered so they physically unholster their firearm on enemy contact!
        if (owner.Has<Asswipe.Shared.Components.AI.AiComponent>() && owner.Get<Asswipe.Shared.Components.AI.AiComponent>().DrawWeapons && owner.Has<HolsterComponent>())
            GiveHolstered(owner, id);
        else
            Give(owner, id);
    }

    [Event]
    public void OnPickup(Entity owner, ref ItemPickedUpEvent ev)
    {
        if (!ev.Item.Has<WeaponItemComponent>()) return;
        ref var item = ref ev.Item.Get<WeaponItemComponent>();
        if (item.Ammo < 0) item.Ammo = ItemFactory.StartingAmmo(Proto.TryIndex<CombatWeaponPrototype>(item.Weapon));
    }

    public static HolsterSlot? Destination(List<HolsterSlot> slots, CombatWeaponPrototype weapon, HolsterSlot? source)
    {
        HolsterSlot? fallback = null;
        foreach (var slot in slots)
        {
            if (slot != source && slot.Storage.Item != Entity.Null || !slot.Takes(weapon)) continue;
            if (slot.ReservedFor == weapon.ID) return slot;
            if (slot.ReservedFor == null) fallback ??= slot;
        }
        return fallback;
    }

    public void Swap(Entity owner, Entity current, Entity target)
    {
        if (new WeaponView(owner).Held != current || !owner.Has<HolsterComponent>()) return;
        var slots = owner.Get<HolsterComponent>().Slots;
        var source = target == Entity.Null ? null : slots.FirstOrDefault(s => s.Storage.Item == target);
        if (target != Entity.Null && (source == null || !SkeletonHierarchy.IsAlive(target) || target.Has<Shared.Components.ParentComponent>())) return;
        var free = _hands.FreeHands(owner);
        if (current != Entity.Null)
        {
            var weapon = Proto.TryIndex<CombatWeaponPrototype>(current.Get<WeaponItemComponent>().Weapon);
            if (weapon == null) return;
            var dest = Destination(slots, weapon, source);
            if (dest == null || target != Entity.Null && free + HandsSystem.All(owner).Count(h => HandsSystem.Held(h) == current) < HandsSystem.Required(target)) return;
            if (!_hands.Unparent(owner, current)) return;
            dest.Storage.Item = current;
            if (dest == source) source = null;
        }
        if (target != Entity.Null && _hands.Grip(owner, target, HandsSystem.SelectFree(owner, target)) && source != null)
            source.Storage.Item = Entity.Null;
    }

    public void Consume(Entity owner, Entity item)
    {
        if (_hands.LetGo(owner, item)) DespawnEntity(item);
    }
}
