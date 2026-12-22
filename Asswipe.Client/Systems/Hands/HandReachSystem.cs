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
        (item.Has<FloorItemComponent>() ? !item.Get<FloorItemComponent>().Falling : item.Has<ItemComponent>());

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

    /// <summary>Hands busy reaching for gear can't block or parry.</summary>
    [Event]
    public void OnCanAct(Entity<HandReachComponent> ent, ref CanActEvent ev)
    {
        if (ev.Cancelled) return;
        ev.Cancelled = ev.Kind == ActKind.Guard && ent.Comp.Busy;
    }

    public bool Grab(Entity e, Entity item, PickupSource? source = null)
    {
        if (!SkeletonHierarchy.IsAlive(e) || e == item || Busy(e) || !e.Has<TransformComponent>() || !ActRules.CanAct(e)) return false;
        Vector3D<double> target;
        float duration = Config(e).ReachSeconds;
        if (source is { } from)
        {
            if (!_attached.Locate(from, item, out target) ||
                !CloseEnough(e, from, target)) return false;
            if ((from.Action != PickupAction.Grab || from.FromHand && from.Owner == e) &&
                HandsSystem.Held(HandsSystem.Active(e)) != Entity.Null) return false;
            duration = from.Action switch
            {
                PickupAction.Open => item.Get<InventoryGridComponent>().OpenSeconds,
                PickupAction.RemoveWear => item.Get<ContainerComponent>().RemoveSeconds,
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
        bool valid = SkeletonHierarchy.IsAlive(item) && reach.Grips!.All(h => HandsSystem.Valid(h)
            && HandsSystem.All(e).Contains(h) && HandsSystem.Held(h) == (reach.Dropping ? item : Entity.Null));
        if (valid && reach.Source is { } source)
            valid = _attached.Locate(source, item, out reach.Target) &&
                (source.Action == PickupAction.Grab && !(source.FromHand && source.Owner == e) ||
                 HandsSystem.Active(e) == reach.Grips![0]);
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

        if (reach.Dropping)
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
