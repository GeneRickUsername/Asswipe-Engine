using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Systems.IK;

namespace Asswipe.Client.Systems.Hands;

public sealed class HandsSystem : EntitySystem
{
    [Dependency] private EntityHierarchySystem _hierarchy = default!;
    [Dependency] private LooseBodySystem _bodies = default!;

    public static bool Valid(Entity hand) => SkeletonHierarchy.IsAlive(hand) && hand.Has<HandComponent>() && !hand.Has<UselessHandComponent>();

    public static Entity[] All(Entity owner) =>
        SkeletonHierarchy.IsAlive(owner) && owner.Has<HandsComponent>() ? owner.Get<HandsComponent>().Hands ?? [] : [];

    public static Entity Held(Entity hand)
    {
        if (!Valid(hand)) return Entity.Null;
        ref var grip = ref hand.Get<HandComponent>();
        if (!SkeletonHierarchy.IsAlive(grip.Held)) grip.Held = Entity.Null;
        return grip.Held;
    }

    /// <summary>The hand has hold of part of a body.</summary>
    public static bool Holding(Entity hand) => SkeletonHierarchy.IsAlive(hand) && hand.Has<HandHoldComponent>();

    /// <summary>The hand works and has neither an item nor a body in it.</summary>
    public static bool Free(Entity hand) => Valid(hand) && Held(hand) == Entity.Null && !Holding(hand);

    public int FreeHands(Entity owner) => All(owner).Count(Free);

    /// <summary>Closes a free hand on part of a body (a grapple). It takes no item until <see cref="ReleaseHold"/>.</summary>
    public bool TakeHold(Entity owner, Entity hand, Entity body, Entity part)
    {
        if (body == owner || !SkeletonHierarchy.IsAlive(body) || !SkeletonHierarchy.IsAlive(part) || !Free(hand) || !All(owner).Contains(hand)) return false;
        AddComponent(hand, new HandHoldComponent { Body = body, Part = part });
        var ev = new HoldTakenEvent(owner, hand, body, part);
        EventBus.Raise(body, ref ev);
        EventBus.Raise(owner, ref ev);
        return true;
    }

    public bool ReleaseHold(Entity owner, Entity hand)
    {
        if (!Holding(hand)) return false;
        var hold = hand.Get<HandHoldComponent>();
        RemoveComponent<HandHoldComponent>(hand);
        var ev = new HoldReleasedEvent(owner, hand, hold.Body, hold.Part);
        EventBus.Raise(hold.Body, ref ev);
        EventBus.Raise(owner, ref ev);
        return true;
    }

    public Entity HeldIn(Entity owner, bool left) =>
        Held(All(owner).FirstOrDefault(h => Valid(h) && h.Get<HandComponent>().Left == left, Entity.Null));

    public static Entity Active(Entity owner)
    {
        var hands = All(owner);
        if (hands.Length == 0) return Entity.Null;
        var active = owner.Has<ActiveHandComponent>() ? owner.Get<ActiveHandComponent>().Hand : Entity.Null;
        return Valid(active) && hands.Contains(active) ? active : hands.FirstOrDefault(Valid, Entity.Null);
    }

    public bool SwitchHand(Entity owner)
    {
        var hands = All(owner);
        if (hands.Length == 0 || !ActRules.CanAct(owner)) return false;
        var previous = Active(owner);
        int at = Array.IndexOf(hands, previous);
        for (int i = 1; i <= hands.Length; i++)
        {
            var next = hands[(at + i) % hands.Length];
            if (!Valid(next) || next == previous) continue;
            if (!owner.Has<ActiveHandComponent>()) AddComponent(owner, new ActiveHandComponent());
            owner.Get<ActiveHandComponent>().Hand = next;
            var changed = new ActiveHandChangedEvent(previous, next);
            EventBus.Raise(owner, ref changed);
            return true;
        }
        return false;
    }

    public static int Required(Entity item)
    {
        var ev = new GripRequirementEvent(1);
        EventBus.Raise(item, ref ev);
        return Math.Max(1, ev.Count);
    }

    public static Entity[] SelectFree(Entity owner, Entity item)
    {
        var active = Active(owner);
        int need = Required(item);
        var hands = All(owner).Where(Free)
            .OrderByDescending(h => h == active).Take(need).ToArray();
        return hands.Length == need ? hands : [];
    }

    // The reach system handles world interactions. A completed reach or an equipment
    // change can commit a grip without starting a second animation.
    internal bool Grip(Entity owner, Entity item, Entity[] hands, Entity? previous = null)
    {
        if (!SkeletonHierarchy.IsAlive(item) || item == owner || (previous == null && item.Has<ParentComponent>()) ||
            hands.Length == 0 || hands.Length != Required(item)) return false;
        foreach (var hand in hands)
            if (!Free(hand) || !All(owner).Contains(hand) || hand == item) return false;
        if (previous is { } from && !Unparent(from, item)) return false;
        if (!item.Has<TransformComponent>()) AddComponent(item, new TransformComponent());
        if (item.Has<FloorItemComponent>()) RemoveComponent<FloorItemComponent>(item);
        _bodies.Still(item);
        _hierarchy.AttachChild(hands[0], item);
        item.Get<TransformComponent>().Position = default;
        foreach (var hand in hands) hand.Get<HandComponent>().Held = item;
        return true;
    }

    public bool LetGo(Entity owner, Entity item)
    {
        if (!SkeletonHierarchy.TryGetParent(item, out var parent) || !Unparent(owner, item)) return false;
        var ev = new ItemReleasedEvent(item, parent);
        EventBus.Raise(owner, ref ev);
        return true;
    }

    internal bool Unparent(Entity owner, Entity item)
    {
        if (!SkeletonHierarchy.TryGetParent(item, out var parent) || !All(owner).Contains(parent) || Held(parent) != item) return false;
        var world = SkeletonHierarchy.ComputeWorldMatrix(item);
        var turn = item.Has<LooseBodyComponent>() ? FABRIKSolverSystem.ComputeWorldRotation(item) : item.Get<TransformComponent>().Rotation;
        foreach (var hand in All(owner))
            if (Held(hand) == item) hand.Get<HandComponent>().Held = Entity.Null;
        _hierarchy.DetachChild(parent, item);
        item.Get<TransformComponent>().Position = world.GetTranslation();
        item.Get<TransformComponent>().Rotation = turn;
        return true;
    }
}
