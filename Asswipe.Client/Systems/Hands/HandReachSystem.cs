using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Shared.Items;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Events.Hands;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Hands;

public sealed class HandReachSystem : EntitySystem
{
    [Dependency] private AttachedPickupSystem _attached = default!;
    [Dependency] private HandsSystem _hands = default!;
    private readonly QueryDescription _query = new QueryDescription().WithAll<HandReachComponent, TransformComponent>();
    private readonly List<Entity> _owners = new();
    private readonly QueryDescription _slots = new QueryDescription().WithAll<ContainerComponent>();
    private readonly QueryDescription _bags = new QueryDescription().WithAll<InventoryGridComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -55;

    internal static HandRigComponent Config(Entity e) => e.Has<HandRigComponent>() ? e.Get<HandRigComponent>() : new();

    private static bool WithinReach(Entity e, Vector3D<double> point) =>
        e.Has<TransformComponent>() && (point - e.Get<TransformComponent>().Position).Length <= Config(e).Reach;

    private readonly QueryDescription _holsters = new QueryDescription().WithAll<HolsterComponent>();

    private static bool WorldItem(Entity item) => !item.Has<CarriedUnseenComponent>() &&
        (!item.Has<ArmorPieceComponent>() || !SkeletonHierarchy.IsAlive(item.Get<ArmorPieceComponent>().Wearer)) &&
        item.Has<TransformComponent>() && !item.Has<ParentComponent>() &&
        (item.Has<FloorItemComponent>() ? !item.Get<FloorItemComponent>().Falling : item.Has<ItemComponent>() || item.Has<ArmorPieceComponent>() || item.Has<ContainerComponent>());

    public bool Loose(Entity item)
    {
        if (!SkeletonHierarchy.IsAlive(item) || !WorldItem(item)) return false;
        // Containers also store references without a transform parent.
        bool stored = false;
        Core.World.Query(in _slots, (Entity _, ref ContainerComponent c) =>
        {
            if (c.Slots != null) foreach (var slot in c.Slots) if (slot.Item == item) stored = true;
        });
        Core.World.Query(in _bags, (Entity _, ref InventoryGridComponent grid) =>
        {
            if (grid.Entries != null) foreach (var entry in grid.Entries) if (entry.Item == item) stored = true;
        });
        Core.World.Query(in _holsters, (Entity _, ref HolsterComponent holster) =>
        {
            if (holster.Slots != null) foreach (var slot in holster.Slots) if (slot.Storage.Item == item) stored = true;
        });
        return !stored;
    }

    public static bool Busy(Entity e) => e.Has<HandReachComponent>() && e.Get<HandReachComponent>().Busy;

    public static double AttachedDistance(Entity actor, Vector3D<double> point)
    {
        var delta = point - actor.Get<TransformComponent>().Position;
        // Worn items are normally at waist or chest height. Measure from the torso, not the feet.
        delta.Y -= Math.Clamp(delta.Y, 0, 1.4);
        return delta.Length;
    }

    internal static bool CloseEnough(Entity actor, PickupSource source, Vector3D<double> point)
    {
        float range = Config(actor).Reach;
        return AttachedDistance(actor, point) <= range && (actor == source.Owner ||
            (actor.Get<TransformComponent>().Position - source.Owner.Get<TransformComponent>().Position).Length <= range);
    }

<<<<<<< HEAD
    public bool Interact(Entity actor, Entity target, PickupSource? source = null, int x = -1, int y = -1)
    {
        if (!SkeletonHierarchy.IsAlive(actor) || !actor.Has<TransformComponent>() || Busy(actor) ||
            !SkeletonHierarchy.IsAlive(target)) return false;
        var hand = HandsSystem.Active(actor);
        var tool = HandsSystem.Held(hand);
        if (tool == Entity.Null || tool == target) return false;
        Vector3D<double> point;
        if (source is { } from)
        {
            if (!_attached.Locate(from, target, out point) || !CloseEnough(actor, from, point)) return false;
        }
        else
        {
            if (!Loose(target)) return false;
            point = target.Get<TransformComponent>().Position;
            if (!WithinReach(actor, point)) return false;
        }
        float duration = Config(actor).ReachSeconds;
        if (source?.Action == PickupAction.Wear)
            duration = tool.Has<ContainerComponent>() ? tool.Get<ContainerComponent>().RemoveSeconds : 1f;
        else if (target.Has<ContainerComponent>() || target.Has<InventoryGridComponent>())
            duration = ItemRules.HandlingSeconds(tool.Has<ItemComponent>() ? tool.Get<ItemComponent>().Size : ItemSize.Small);
        var grips = HandsSystem.All(actor).Where(h => HandsSystem.Held(h) == tool).ToArray();
        AddComponent(actor, new HandReachComponent
        {
            Item = target, Grips = grips, Source = source, Duration = duration, Target = point,
            Interaction = new HeldInteraction(tool, hand, x, y)
        });
        return true;
=======
    /// <summary>Hands busy reaching for gear can't block or parry.</summary>
    [Event]
    public void OnCanAct(Entity<HandReachComponent> ent, ref CanActEvent ev)
    {
        if (ev.Cancelled) return;
        ev.Cancelled = ev.Kind == ActKind.Guard && ent.Comp.Busy;
>>>>>>> f612d509335bbd1d3fa475b9639f6c3bffbde40a
    }

    public bool Grab(Entity e, Entity item, PickupSource? source = null)
    {
<<<<<<< HEAD
        if (!SkeletonHierarchy.IsAlive(e) || e == item || Busy(e) || !e.Has<TransformComponent>()) return false;
        if (HandsSystem.Held(HandsSystem.Active(e)) != Entity.Null ||
            source?.Action is PickupAction.Wear or PickupAction.UseWorn or PickupAction.GridStore) return false;
=======
        if (!SkeletonHierarchy.IsAlive(e) || e == item || Busy(e) || !e.Has<TransformComponent>() || !ActRules.CanAct(e)) return false;
>>>>>>> f612d509335bbd1d3fa475b9639f6c3bffbde40a
        Vector3D<double> target;
        float duration = Config(e).ReachSeconds;
        if (source is { } from)
        {
            if (!_attached.Locate(from, item, out target) ||
                !CloseEnough(e, from, target)) return false;
            duration = from.Action switch
            {
<<<<<<< HEAD
                PickupAction.Open => 1f,
                PickupAction.RemoveWear => item.Has<ContainerComponent>() ? item.Get<ContainerComponent>().RemoveSeconds : 1f,
=======
                PickupAction.Open => item.Get<InventoryGridComponent>().OpenSeconds,
                PickupAction.RemoveWear => item.Get<ContainerComponent>().RemoveSeconds,
>>>>>>> f612d509335bbd1d3fa475b9639f6c3bffbde40a
                _ when from.FromHand && from.Owner == e => Config(e).ReachSeconds,
                _ => ItemRules.HandlingSeconds(item.Has<ItemComponent>() ? item.Get<ItemComponent>().Size : ItemSize.Small)
            };
            if (from.Action == PickupAction.GridTake && !BagGridSystem.MayView(e, from.Owner, from.Bag)) return false;
            if (from.Owner != e) duration *= ItemRules.PickpocketTimeScale;
        }
        else
        {
            if (!Loose(item)) return false;
            target = item.Get<TransformComponent>().Position;
            if (!WithinReach(e, target)) return false;
        }
        var grips = HandsSystem.SelectFree(e, item);
        if (grips.Length == 0) return false;
        if (source?.Action != PickupAction.Open)
        {
            var attempt = new AttemptPickupEvent(item, grips[0]);
            EventBus.Raise(e, ref attempt);
            if (attempt.Cancelled) return false;
        }
        if (!SkeletonHierarchy.IsAlive(e) ||
            (source is { } check ? !_attached.Locate(check, item, out _) : !Loose(item))) return false;
        AddComponent(e, new HandReachComponent { Item = item, Target = target, Grips = grips, Source = source, Duration = duration });
        return true;
    }

    public bool DropHeld(Entity e, Vector3D<double> ground)
    {
        if (!SkeletonHierarchy.IsAlive(e) || Busy(e) || !WithinReach(e, ground) || !ActRules.CanAct(e)) return false;
        var item = HandsSystem.Held(HandsSystem.Active(e));
        if (item == Entity.Null || !SkeletonHierarchy.TryGetParent(item, out var primary)) return false;
        var grips = HandsSystem.All(e).Where(h => HandsSystem.Held(h) == item).OrderByDescending(h => h == primary).ToArray();
        if (grips.Length == 0 || grips[0] != primary) return false;
        AddComponent(e, new HandReachComponent { Item = item, Target = ground, Grips = grips, Dropping = true });
        return true;
    }

    public override void Update(float deltaTime)
    {
        _owners.Clear();
        Core.World.Query(in _query, (Entity e, ref HandReachComponent reach) => { if (reach.Busy) _owners.Add(e); });
        foreach (var e in _owners)
            if (SkeletonHierarchy.IsAlive(e) && Busy(e)) Step(e, deltaTime);
    }

    private void Step(Entity e, float dt)
    {
        // Pain, a knockout or death in the middle of a reach lets it go.
        if (!ActRules.CanAct(e))
        {
            e.Get<HandReachComponent>() = default;
            return;
        }
        var config = Config(e);
        var reach = e.Get<HandReachComponent>();
        if (reach.Returning)
        {
            reach.Progress -= dt / MathF.Max(float.Epsilon, config.ReturnSeconds);
            e.Get<HandReachComponent>() = reach.Progress > 0 ? reach : default;
            return;
        }

        var item = reach.Item;
        var expected = reach.Interaction?.Tool ?? (reach.Dropping ? item : Entity.Null);
        bool valid = SkeletonHierarchy.IsAlive(item) && reach.Grips!.All(h => HandsSystem.Valid(h)
            && HandsSystem.All(e).Contains(h) && HandsSystem.Held(h) == expected);
        if (valid && !reach.Dropping)
            valid = HandsSystem.Active(e) == (reach.Interaction?.Hand ?? reach.Grips![0]);
        if (valid && reach.Source is { } source)
            valid = _attached.Locate(source, item, out reach.Target);
        else if (valid && !reach.Dropping)
        {
            valid = WorldItem(item);
            if (valid) reach.Target = item.Get<TransformComponent>().Position;
        }
        if (!valid || (reach.Source is { } src ? !CloseEnough(e, src, reach.Target) : !WithinReach(e, reach.Target)))
        {
            e.Get<HandReachComponent>() = default;
            return;
        }

        // Leave a full evaluation at contact before changing the hierarchy.
        bool contact = reach.Progress >= 1f;
        reach.Progress = Math.Clamp(reach.Progress + dt / MathF.Max(float.Epsilon, reach.Duration > 0 ? reach.Duration : config.ReachSeconds), 0f, 1f);
        reach.Returning = contact;
        e.Get<HandReachComponent>() = reach;
        if (!contact) return;

        if (reach.Interaction is { } use)
        {
            if (reach.Source == null && !Loose(item)) return;
            var interaction = new ItemInteractionEvent(e, use.Hand, use.Tool, item, reach.Source, use.X, use.Y);
            EventBus.Raise(item, ref interaction);
            if (!interaction.Handled && HandsSystem.Held(use.Hand) == use.Tool && SkeletonHierarchy.IsAlive(item))
                EventBus.Raise(use.Tool, ref interaction);
            var result = new AttachedPickupResultEvent(item, reach.Source?.Owner ?? e, interaction.Handled);
            EventBus.Raise(e, ref result);
        }
        else if (reach.Dropping)
        {
            if (!_hands.LetGo(e, item)) return;
            item.Get<TransformComponent>().Position = reach.Target + new Vector3D<double>(0, config.DropHeight, 0);
            AddComponent(item, new FloorItemComponent { Falling = true, Ground = reach.Target.Y, Gravity = config.Gravity });
        }
        else
        {
            if (reach.Source is { } origin)
            {
                bool taken = _attached.Take(e, origin, item, reach.Grips!);
                var result = new AttachedPickupResultEvent(item, origin.Owner, taken);
                EventBus.Raise(e, ref result);
                if (!taken || origin.Action == PickupAction.Open) return;
            }
            else if (!Loose(item) || !_hands.Grip(e, item, reach.Grips!)) return;
            var pickup = new ItemPickedUpEvent(item, reach.Grips![0]);
            EventBus.Raise(e, ref pickup);
        }
    }
}
