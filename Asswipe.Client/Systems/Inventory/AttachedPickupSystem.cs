using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Networking;
using Asswipe.Client.Systems.Roll;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Maps;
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
    [Dependency] private BagGridSystem _bags = default!;
    [Dependency] private ItemSyncSystem _sync = default!;

    public static bool InActiveHand(PickupSource source, Entity item) =>
        source.FromHand && HandsSystem.Held(HandsSystem.Active(source.Owner)) == item;

    private static PickupAction? WornAction(Entity owner, Entity piece)
    {
        if (!SkeletonHierarchy.IsAlive(piece) || !piece.Has<ArmorPieceComponent>() ||
            piece.Get<ArmorPieceComponent>().Wearer != owner ||
            piece.Has<ParentComponent>() || !owner.Has<WornArmorComponent>() ||
            !owner.Get<WornArmorComponent>().Pieces.Contains(piece)) return null;
        if (piece.Has<InventoryGridComponent>())
        {
            if (piece.Get<InventoryGridComponent>().IsOpen) return PickupAction.Close;
            return Asswipe.Client.Engine.Input.IsKeyDown(Silk.NET.Input.Key.ShiftLeft) || Asswipe.Client.Engine.Input.IsKeyDown(Silk.NET.Input.Key.ShiftRight)
                ? PickupAction.RemoveWear
                : PickupAction.Open;
        }
        return PickupAction.RemoveWear;
    }

    private static bool Holds(Entity piece) =>
        piece.Has<ContainerComponent>() && piece.Get<ContainerComponent>().Slots.Any(s => SkeletonHierarchy.IsAlive(s.Item));

    /// <summary>Your own belt comes off with all that is on it. Someone else's has to be empty.</summary>
    private static bool MayRemove(Entity actor, Entity owner, Entity piece) => actor == owner || !Holds(piece);

    public bool Locate(PickupSource source, Entity item, out Vector3D<double> point) =>
        LocatePose(source, item, out point, out _, out _);

    /// <summary>Locates a worn/slotted item's world position and (when in a holster or container slot) its hand-aligned grip rotation.</summary>
    public bool LocatePose(PickupSource source, Entity item, out Vector3D<double> point, out Quaternion rotation, out bool hasRotation) =>
        LocatePose(source, item, out point, out rotation, out _, out hasRotation);

    /// <summary>
    /// Locates a worn/slotted item's world position, its hand-effector-aligned grip rotation (<paramref name="rotation"/>),
    /// and its raw stowed weapon-frame rotation (<paramref name="rawWeaponRotation"/>) for accurate scabbard bore extraction.
    /// </summary>
    public bool LocatePose(PickupSource source, Entity item, out Vector3D<double> point, out Quaternion rotation, out Quaternion rawWeaponRotation, out bool hasRotation)
    {
        point = default;
        rotation = Quaternion.Identity;
        rawWeaponRotation = Quaternion.Identity;
        hasRotation = false;
        var owner = source.Owner;
        if (!SkeletonHierarchy.IsAlive(owner) || !SkeletonHierarchy.IsAlive(item) || !owner.Has<TransformComponent>()) return false;
        if (source.Action == PickupAction.Wear)
            return item == owner && _wear.WearPoint(owner, HandsSystem.Held(HandsSystem.Active(owner)), out point);
        if (source.Action == PickupAction.UseWorn && source.Slot is { } free)
            return Find(owner, free, out var into, out int index) && into == item && _inventory.TrySlotWorld(into, index, out point, out _);
        if (source.Action == PickupAction.UseWorn)
            return item.Has<ArmorPieceComponent>() && item.Get<ArmorPieceComponent>().Wearer == owner &&
                _armor.TryWornPose(in item.Get<ArmorPieceComponent>(), out point, out _);
        if (source.Action == PickupAction.GridStore)
        {
            if (!BagGridSystem.Accessible(owner, item)) return false;
            point = BagPouchWorld(item);
            return true;
        }
        if (source.Action == PickupAction.GridTake)
        {
            var bag = source.Bag;
            if (!BagGridSystem.Accessible(owner, bag) || item.Has<ParentComponent>() ||
                bag.Get<InventoryGridComponent>().Entries?.Any(entry => entry.Item == item) != true) return false;
            point = BagPouchWorld(bag);
            return true;
        }
        if (source.Action != PickupAction.Grab)
        {
            if (source.Action is PickupAction.Open or PickupAction.Close)
            {
                if (!SkeletonHierarchy.IsAlive(item) || !item.Has<InventoryGridComponent>()) return false;
                if (item.Has<ArmorPieceComponent>() && item.Get<ArmorPieceComponent>().Wearer == owner)
                {
                    point = BagPouchWorld(item);
                    return true;
                }
                if (BagGridSystem.IsGroundBag(item) || HandsSystem.All(owner).Any(h => HandsSystem.Held(h) == item))
                {
                    point = BagPouchWorld(item);
                    return true;
                }
                return false;
            }
            if (WornAction(owner, item) != source.Action) return false;
            return _armor.TryWornPose(in item.Get<ArmorPieceComponent>(), out point, out _);
        }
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
                if (socket.Storage == source.Slot && HolsterSystem.TryHolsterWorld(owner, PoseAuthoring.GetRigFrame(owner), socket, out var pos, out var rot))
                {
                    point = pos;
                    rawWeaponRotation = rot;
                    rotation = rot;
                    AlignHandToWeaponSlot(owner, item, ref point, ref rotation);
                    hasRotation = true;
                    return true;
                }
        if (_inventory.AppliedTo(owner) is not { } applied) return false;
        foreach (var entry in applied.Attached)
            if (entry.Item == item && Slot(entry.Container, entry.Slot) == source.Slot &&
                _inventory.TrySlotWorld(entry.Container, entry.Slot, out point, out rotation))
            {
                rawWeaponRotation = rotation;
                AlignHandToWeaponSlot(owner, item, ref point, ref rotation);
                hasRotation = true;
                return true;
            }
        return false;
    }

    private void AlignHandToWeaponSlot(Entity owner, Entity item, ref Vector3D<double> point, ref Quaternion rotation)
    {
        if (!item.Has<WeaponItemComponent>() ||
            Proto.TryIndex<Asswipe.Shared.Prototypes.Combat.WeaponDefinitionPrototype>(item.Get<WeaponItemComponent>().Weapon) is not { } def)
            return;
        rotation = HandSockets.Stowed(def, rotation);
        if (def.FindSocket(Asswipe.Shared.Prototypes.Combat.WeaponSocketKind.Grip) is { Hand.Length: > 0 } grip)
            HandSockets.ToEffector(owner, NaturalWeaponsComponent.HandBoneOf(owner, def.HandBone), grip.Hand, ref point, ref rotation);
    }

    private static Vector3D<double> BagPouchWorld(Entity bag)
    {
        var world = SkeletonHierarchy.ComputeWorldMatrix(bag);
        var pos = world.GetTranslation();
        if (bag.Has<InventoryGridComponent>())
        {
            Vector3 offset = bag.Get<InventoryGridComponent>().PouchOffset;
            if (offset.LengthSquared() > 1e-6f)
            {
                var rot = Asswipe.Shared.Physics.BoneColliderMath.ExtractRotation(world);
                pos += Vector3.Transform(offset, rot).ToDouble();
            }
        }
        return pos;
    }

    private static ContainerSlot? Slot(Entity container, int index)
    {
        if (!SkeletonHierarchy.IsAlive(container) || !container.Has<ContainerComponent>()) return null;
        var slots = container.Get<ContainerComponent>().Slots;
        return index >= 0 && index < slots.Count ? slots[index] : null;
    }

    /// <summary>The worn container a slot belongs to, and which of its slots it is.</summary>
    private static bool Find(Entity owner, ContainerSlot slot, out Entity container, out int index)
    {
        container = Entity.Null;
        index = -1;
        if (!owner.Has<WornArmorComponent>() || owner.Get<WornArmorComponent>().Pieces is not { } pieces) return false;
        foreach (var piece in pieces)
        {
            if (!SkeletonHierarchy.IsAlive(piece) || !piece.Has<ContainerComponent>()) continue;
            index = piece.Get<ContainerComponent>().Slots.IndexOf(slot);
            if (index < 0) continue;
            container = piece;
            return true;
        }
        return false;
    }

    /// <summary>
    /// How far (m) the cursor passes from a slot's item, which is taken as a short stretch along its own length. A slot
    /// round the far side of the body counts as further, so the one in front wins.
    /// </summary>
    private float Miss(Entity container, int index, Vector3D<double> origin, Vector3 dir)
    {
        if (!_inventory.TrySlotWorld(container, index, out var at, out var turn)) return float.MaxValue;
        Vector3 half = Vector3.Transform(Vector3.UnitZ, turn) * SlotHalfLength;
        float behind = _armor.TryWornPose(in container.Get<ArmorPieceComponent>(), out var middle, out _)
            ? Math.Max(0f, Vector3.Dot((at - middle).ToFloat(), dir) - FarSide) : 0f;
        return LineToSegment((at - origin).ToFloat() - half, half * 2f, dir) + behind;
    }

    /// <summary>Distance between the line through zero along <paramref name="dir"/> (unit) and a segment.</summary>
    private static float LineToSegment(Vector3 start, Vector3 along, Vector3 dir)
    {
        // Seen along the line, it is a point and a segment in a plane.
        start -= dir * Vector3.Dot(start, dir);
        along -= dir * Vector3.Dot(along, dir);
        float t = along.LengthSquared() > 1e-10f ? Math.Clamp(-Vector3.Dot(start, along) / along.LengthSquared(), 0f, 1f) : 0f;
        return (start + along * t).Length();
    }

    /// <summary>The cursor is on one of the bands of a worn piece.</summary>
    private bool OnBand(Entity piece, Vector3D<double> origin, Vector3 dir, out float distance)
    {
        distance = float.MaxValue;
        ref var armor = ref piece.Get<ArmorPieceComponent>();
        if (!_armor.TryWornPose(in armor, out var at, out var turn)) return false;
        foreach (var panel in armor.Panels)
        {
            ArmorPieceSystem.PanelWorld(panel, at, turn, armor.WornScale, out var centre, out var facing, out var size);
            var half = new Vector3(size.X * 0.5f + BandMargin, size.Y * 0.5f + BandMargin, panel.ThicknessM * 0.5f);
            if (MapMath.RayBox(Vector3.Zero, dir, (centre - origin).ToFloat(), facing, half, BandRay, out float hit, out _)) distance = Math.Min(distance, hit);
        }
        return distance < float.MaxValue;
    }

    /// <summary>The free slot nearest the cursor that takes the item, in a container that lies about (-1: none does).</summary>
    public int FreeSlot(Entity container, Entity item, Vector3D<double> origin, Vector3 dir)
    {
        if (!container.Has<ContainerComponent>()) return -1;
        var slots = container.Get<ContainerComponent>().Slots;
        var weapon = _inventory.WeaponOf(item);
        int best = -1;
        float miss = float.MaxValue;
        for (int i = 0; i < slots.Count; i++)
        {
            if (SkeletonHierarchy.IsAlive(slots[i].Item) || !slots[i].Takes(item, weapon) || !_inventory.TryContentWorld(container, i, out var at, out _)) continue;
            float distance = Vector3.Cross(dir, (at - origin).ToFloat()).Length();
            if (distance >= miss) continue;
            best = i;
            miss = distance;
        }
        return best;
    }

    /// <summary>How far (m) from its middle a stored item can be clicked, and how near the cursor has to be to mean it and not the belt.</summary>
    public const float SlotHalfLength = 0.08f, SlotRadius = 0.03f;
    /// <summary>A slot this far (m) behind the middle of its belt is on the far side.</summary>
    private const float FarSide = 0.1f;
    /// <summary>How far (m) beside a belt's band a click still counts, and how far away it is looked for.</summary>
    private const float BandMargin = 0.015f, BandRay = 1000f;

    private struct Best()
    {
        public PickupSource Source;
        public Entity Target = Entity.Null;
        public Vector3D<double> Point;
        public float Miss = float.MaxValue, Depth = float.MaxValue;

        public void Offer(PickupSource source, Entity target, Vector3D<double> point, float miss, float depth)
        {
            if (miss > Miss || miss == Miss && depth >= Depth) return;
            (Source, Target, Point, Miss, Depth) = (source, target, point, miss, depth);
        }
    }

    /// <summary>
    /// What the cursor is on, of all that is held, stored or worn by anyone. An item it is right on comes first. Then, with an
    /// empty hand, the band of a belt, which takes the belt off; with something in hand, the free slot nearest the cursor that
    /// takes it. Then whatever is nearest.
    /// </summary>
    public bool Pick(Entity actor, Vector3D<double> origin, Vector3 dir, out PickupSource source, out Entity target, out Vector3D<double> point, out float miss, out float depth)
    {
        var active = HandsSystem.Active(actor);
        var tool = HandsSystem.Held(active);
        bool open = tool == Entity.Null;
        var weapon = open ? null : _inventory.WeaponOf(tool);
        var thing = new Best();
        var belt = new Best();
        bool banded = false; // on the band of a belt with a free slot for what is in hand
        void Test(ref Best best, PickupSource candidate, Entity item)
        {
            if (item == Entity.Null || item == tool || !Locate(candidate, item, out var pos)) return;
            var rel = (pos - origin).ToFloat();
            float along = Vector3.Dot(rel, dir);
            float distance = candidate.Slot is { } slot && Find(candidate.Owner, slot, out var container, out int index)
                ? Miss(container, index, origin, dir) : Vector3.Cross(dir, rel).Length();
            if (along >= 0 && distance <= AltClickSystem.WornRadius) best.Offer(candidate, item, pos, distance, along);
        }
        Core.World.Query(in _bodies, (Entity body) =>
        {
            foreach (var hand in HandsSystem.All(body))
                if (body != actor || hand != active)
                    Test(ref thing, new(body, hand, null), HandsSystem.Held(hand));
            if (!open && body == actor && tool.Has<ArmorPieceComponent>())
                Test(ref thing, new(actor, Entity.Null, null, PickupAction.Wear), actor);
            if (body.Has<WornArmorComponent>() && body.Get<WornArmorComponent>().Pieces is { } pieces)
                foreach (var piece in pieces)
                {
                    if ((!open ? PickupAction.UseWorn : WornAction(body, piece)) is not { } action) continue;
                    var worn = new PickupSource(body, Entity.Null, null, action);
                    bool remove = action == PickupAction.RemoveWear;
                    if (!remove || !Holds(piece)) Test(ref thing, worn, piece);
                    // Also allow clicking directly on the worn bag's armor socket (not just its pouch latch) to open/close it!
                    if (action is PickupAction.Open or PickupAction.Close && piece.Has<ArmorPieceComponent>() &&
                        _armor.TryWornPose(in piece.Get<ArmorPieceComponent>(), out var socketPos, out _))
                    {
                        var relS = (socketPos - origin).ToFloat();
                        float alongS = Vector3.Dot(relS, dir);
                        float distS = Vector3.Cross(dir, relS).Length();
                        if (alongS >= 0 && distS <= AltClickSystem.WornRadius) thing.Offer(worn, piece, socketPos, distS, alongS);
                    }
                    if (!SkeletonHierarchy.IsAlive(piece) || !piece.Has<ContainerComponent>() || piece.Get<ContainerComponent>().Slots is not { Count: > 0 } slots) continue;
                    if (remove && MayRemove(actor, body, piece) && OnBand(piece, origin, dir, out float hit) && Locate(worn, piece, out var middle))
                        belt.Offer(worn, piece, middle, 0f, hit);
                    if (open || body != actor || !ContainerInteractionSystem.Storable(tool)) continue;
                    banded |= OnBand(piece, origin, dir, out _);
                    foreach (var slot in slots)
                        if (!SkeletonHierarchy.IsAlive(slot.Item) && slot.Takes(tool, weapon))
                            Test(ref belt, new(actor, Entity.Null, slot, PickupAction.UseWorn), piece);
                }
            if (body.Has<HolsterComponent>())
                foreach (var slot in body.Get<HolsterComponent>().Slots)
                    Test(ref thing, new(body, Entity.Null, slot.Storage), slot.Storage.Item);
            if (_inventory.AppliedTo(body) is { } applied)
                foreach (var entry in applied.Attached)
                    if (Slot(entry.Container, entry.Slot) is { } slot)
                        Test(ref thing, new(body, Entity.Null, slot), entry.Item);
        });
        // Beside the belt's own things and its middle, a slot is what is meant.
        bool own = thing.Source.Owner == actor && (thing.Source.Slot != null || thing.Source.Action == PickupAction.UseWorn && thing.Target == belt.Target);
        if (belt.Target != Entity.Null && banded) belt.Miss = 0f;
        bool exact = thing.Miss <= SlotRadius && thing.Source.Action != PickupAction.UseWorn;
        var chosen = belt.Target != Entity.Null && !exact && (own || belt.Miss <= thing.Miss) ? belt : thing;
        (source, target, point, miss, depth) = (chosen.Source, chosen.Target, chosen.Point, chosen.Miss, chosen.Depth);
        return target != Entity.Null;
    }

    public bool Take(Entity actor, PickupSource source, Entity item, Entity[] grips)
    {
        if (source.Action == PickupAction.RemoveWear && !MayRemove(actor, source.Owner, item)) return false;
        bool groundBag = BagGridSystem.IsGroundBag(source.Owner) || (source.Bag != Entity.Null && BagGridSystem.IsGroundBag(source.Bag));
        if (!groundBag && actor != source.Owner && !actor.Has<AdminGhostComponent>() && !_rolls.Pickpocket(actor, source.Owner, InActiveHand(source, item), _sync.PickpocketRandom(actor, item)))
            return false;
        if (!Locate(source, item, out _)) return false;
        if (source.Action == PickupAction.Open)
        {
            item.Get<InventoryGridComponent>().IsOpen = true;
            item.Get<InventoryGridComponent>().OpenedBy = actor;
            return true;
        }
        if (source.Action == PickupAction.Close)
        {
            item.Get<InventoryGridComponent>().IsOpen = false;
            item.Get<InventoryGridComponent>().OpenedBy = Entity.Null;
            return true;
        }
        if (source.Action == PickupAction.GridTake)
        {
            if (!_hands.Grip(actor, item, grips)) return false;
            source.Bag.Get<InventoryGridComponent>().Remove(item);
            _bags.Show(item);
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
