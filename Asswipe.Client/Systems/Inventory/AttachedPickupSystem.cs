using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Roll;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Inventory;

public sealed class AttachedPickupSystem : EntitySystem
{
    [Dependency] private ArmorPieceSystem _armor = default!;
    [Dependency] private WearSystem _wear = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private SkillContestSystem _rolls = default!;
    [Dependency] private HandsSystem _hands = default!;
    private readonly QueryDescription _bodies = new QueryDescription().WithAll<HandsComponent, TransformComponent>();
    public const int ActiveHandBonus = 20;

    public static int ObservationBonus(PickupSource source, Entity item) =>
        source.FromHand && HandsSystem.Held(HandsSystem.Active(source.Owner)) == item ? ActiveHandBonus : 0;

    private static PickupAction? WornAction(Entity owner, Entity piece)
    {
        if (!SkeletonHierarchy.IsAlive(piece) || !piece.Has<ArmorPieceComponent>() ||
            piece.Get<ArmorPieceComponent>().Wearer != owner ||
            piece.Has<ParentComponent>() || !owner.Has<WornArmorComponent>() ||
            !owner.Get<WornArmorComponent>().Pieces.Contains(piece)) return null;
        if (piece.Has<InventoryGridComponent>() && !piece.Get<InventoryGridComponent>().IsOpen) return PickupAction.Open;
        return piece.Has<ContainerComponent>() && piece.Get<ContainerComponent>().Slots.Any(s => SkeletonHierarchy.IsAlive(s.Item)) ? null : PickupAction.RemoveWear;
    }

    public bool Locate(PickupSource source, Entity item, out Vector3D<double> point)
    {
        point = default;
        var owner = source.Owner;
        if (!SkeletonHierarchy.IsAlive(owner) || !SkeletonHierarchy.IsAlive(item) || !owner.Has<TransformComponent>()) return false;
        if (source.Action == PickupAction.Wear)
            return item == owner && _wear.WearPoint(owner, HandsSystem.Held(HandsSystem.Active(owner)), out point);
        if (source.Action == PickupAction.UseWorn)
            return item.Has<ArmorPieceComponent>() && item.Get<ArmorPieceComponent>().Wearer == owner &&
                _armor.TryWornPose(in item.Get<ArmorPieceComponent>(), out point, out _);
        if (source.Action == PickupAction.GridStore)
        {
            if (!BagGridSystem.Accessible(owner, item)) return false;
            point = SkeletonHierarchy.ComputeWorldMatrix(item).GetTranslation();
            return true;
        }
        if (source.Action == PickupAction.GridTake)
        {
            var bag = source.Bag;
            if (!BagGridSystem.Accessible(owner, bag) || item.Has<ParentComponent>() ||
                bag.Get<InventoryGridComponent>().Entries?.Any(entry => entry.Item == item) != true) return false;
            point = SkeletonHierarchy.ComputeWorldMatrix(bag).GetTranslation();
            return true;
        }
        if (source.Action != PickupAction.Grab)
            return WornAction(owner, item) == source.Action && _armor.TryWornPose(in item.Get<ArmorPieceComponent>(), out point, out _);
        if (source.Slot == null)
        {
            if (!HandsSystem.All(owner).Contains(source.Hand) || HandsSystem.Held(source.Hand) != item ||
                !SkeletonHierarchy.TryGetParent(item, out var parent) || parent != source.Hand) return false;
            point = SkeletonHierarchy.ComputeWorldMatrix(source.Hand).GetTranslation();
            return true;
        }
        if (source.Slot.Item != item || item.Has<ParentComponent>()) return false;
        if (owner.Has<HolsterComponent>())
            foreach (var socket in owner.Get<HolsterComponent>().Slots)
                if (socket.Storage == source.Slot && HolsterSystem.TryHolsterWorld(owner, PoseAuthoring.GetRigFrame(owner), socket, out var pos, out _))
                {
                    point = pos.ToDouble();
                    return true;
                }
        if (_inventory.AppliedTo(owner) is not { } applied) return false;
        foreach (var entry in applied.Attached)
            if (entry.Item == item && Slot(entry.Container, entry.Slot) == source.Slot)
                return _inventory.TrySlotWorld(entry.Container, entry.Slot, out point, out _);
        return false;
    }

    private static ContainerSlot? Slot(Entity container, int index)
    {
        if (!SkeletonHierarchy.IsAlive(container) || !container.Has<ContainerComponent>()) return null;
        var slots = container.Get<ContainerComponent>().Slots;
        return index >= 0 && index < slots.Count ? slots[index] : null;
    }

    public bool Pick(Entity actor, Vector3D<double> origin, Vector3 dir, out PickupSource source, out Entity target, out Vector3D<double> point)
    {
        var active = HandsSystem.Active(actor);
        var tool = HandsSystem.Held(active);
        bool open = tool == Entity.Null;
        PickupSource best = default;
        Entity found = Entity.Null;
        Vector3D<double> hit = default;
        float miss = AltClickSystem.WornRadius;
        float depth = float.MaxValue;
        void Test(PickupSource candidate, Entity item)
        {
            if (item == Entity.Null || item == tool || !Locate(candidate, item, out var pos)) return;
            var rel = (pos - origin).ToFloat();
            float along = Vector3.Dot(rel, dir);
            float distance = Vector3.Cross(dir, rel).Length();
            if (along < 0 || distance > miss || distance == miss && along >= depth) return;
            best = candidate;
            found = item;
            hit = pos;
            miss = distance;
            depth = along;
        }
        Core.World.Query(in _bodies, (Entity body) =>
        {
            foreach (var hand in HandsSystem.All(body))
                if (body != actor || hand != active)
                    Test(new(body, hand, null), HandsSystem.Held(hand));
            if (!open && body == actor && tool.Has<ArmorPieceComponent>())
                Test(new(actor, Entity.Null, null, PickupAction.Wear), actor);
            if (body.Has<WornArmorComponent>() && body.Get<WornArmorComponent>().Pieces is { } pieces)
                foreach (var piece in pieces)
                    if ((!open ? PickupAction.UseWorn : WornAction(body, piece)) is { } action)
                        Test(new(body, Entity.Null, null, action), piece);
            if (body.Has<HolsterComponent>())
                foreach (var slot in body.Get<HolsterComponent>().Slots)
                    Test(new(body, Entity.Null, slot.Storage), slot.Storage.Item);
            if (_inventory.AppliedTo(body) is { } applied)
                foreach (var entry in applied.Attached)
                    if (Slot(entry.Container, entry.Slot) is { } slot)
                        Test(new(body, Entity.Null, slot), entry.Item);
        });
        source = best;
        target = found;
        point = hit;
        return found != Entity.Null;
    }

    public bool Take(Entity actor, PickupSource source, Entity item, Entity[] grips)
    {
        if (actor != source.Owner && !_rolls.Opposed(actor, "Pickpocket", source.Owner, "Observation", ObservationBonus(source, item), hideDefense: true, covert: true))
            return false;
        if (!Locate(source, item, out _)) return false;
        if (source.Action == PickupAction.Open)
        {
            item.Get<InventoryGridComponent>().IsOpen = true;
            item.Get<InventoryGridComponent>().OpenedBy = actor;
            return true;
        }
        if (source.Action == PickupAction.GridTake)
        {
            if (!_hands.Grip(actor, item, grips)) return false;
            source.Bag.Get<InventoryGridComponent>().Remove(item);
            if (item.Has<StoredMeshComponent>())
            {
                AddComponent(item, item.Get<StoredMeshComponent>().Mesh);
                RemoveComponent<StoredMeshComponent>(item);
            }
            return true;
        }
        if (source.Action == PickupAction.RemoveWear)
        {
            if (!_hands.Grip(actor, item, grips)) return false;
            _inventory.RemoveWear(source.Owner, item);
            return true;
        }
        if (source.Slot != null)
        {
            if (!_hands.Grip(actor, item, grips)) return false;
            source.Slot.Item = Entity.Null;
            _inventory.ForgetAttachment(source.Owner, item);
        }
        else
        {
            if (!_hands.Grip(actor, item, grips, source.Owner)) return false;
            var released = new ItemReleasedEvent(item, source.Hand);
            EventBus.Raise(source.Owner, ref released);
        }
        return true;
    }
}
