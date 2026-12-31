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

    /// <summary>The hand works and has neither an item, a grapple hold, nor an active LimbUse claim.</summary>
    public static bool Free(Entity hand) =>
        Valid(hand) && Held(hand) == Entity.Null && !Holding(hand) && hand.Get<HandComponent>().InUse == LimbUse.None;

    public int FreeHands(Entity owner) => All(owner).Count(Free);

    /// <summary>
    /// Acquires a free hand from the N-limb array ([0]=Left, [1]=Right, [2..N]=Auxiliary) for <paramref name="use"/>.
    /// When <paramref name="preferAuxiliary"/> is true, grafted auxiliary arms [2..N] are claimed first so primary hands stay free.
    /// </summary>
    public static bool TryAcquire(Entity owner, LimbUse use, out Entity hand, int preferIndex = -1, bool preferAuxiliary = false, Entity usedBy = default)
    {
        hand = Entity.Null;
        if (use == LimbUse.None) return false;
        var hands = All(owner);
        if (hands.Length == 0) return false;

        if (preferIndex >= 0 && preferIndex < hands.Length && Free(hands[preferIndex]))
        {
            hand = hands[preferIndex];
            ClaimHand(hand, use, usedBy);
            return true;
        }
        if (preferAuxiliary)
        {
            for (int i = 2; i < hands.Length; i++)
                if (Free(hands[i])) { hand = hands[i]; ClaimHand(hand, use, usedBy); return true; }
            for (int i = 0; i < Math.Min(2, hands.Length); i++)
                if (Free(hands[i])) { hand = hands[i]; ClaimHand(hand, use, usedBy); return true; }
            return false;
        }
        for (int i = 0; i < hands.Length; i++)
            if (Free(hands[i])) { hand = hands[i]; ClaimHand(hand, use, usedBy); return true; }
        return false;
    }

    private static void ClaimHand(Entity hand, LimbUse use, Entity usedBy)
    {
        ref var h = ref hand.Get<HandComponent>();
        h.InUse = use;
        h.UsedBy = usedBy;
    }

    public static void Release(Entity hand, LimbUse use)
    {
        if (!SkeletonHierarchy.IsAlive(hand) || !hand.Has<HandComponent>()) return;
        ref var h = ref hand.Get<HandComponent>();
        if (use == LimbUse.None || h.InUse == use) { h.InUse = LimbUse.None; h.UsedBy = Entity.Null; }
    }

    public static void ReleaseAll(Entity owner, LimbUse use)
    {
        foreach (var hand in All(owner)) Release(hand, use);
    }

    // ------------------------------------------------------------------ N-Foot array ([0]=Left, [1]=Right, [2..N]=Auxiliary)

    public static bool ValidFoot(Entity foot) => SkeletonHierarchy.IsAlive(foot) && foot.Has<FootComponent>();

    public static Entity[] AllFeet(Entity owner) =>
        SkeletonHierarchy.IsAlive(owner) && owner.Has<FeetComponent>() ? owner.Get<FeetComponent>().Feet ?? [] : [];

    public static bool FreeFoot(Entity foot) => ValidFoot(foot) && foot.Get<FootComponent>().InUse == LimbUse.None;

    public static bool TryAcquireFoot(Entity owner, LimbUse use, out Entity foot, int preferIndex = -1, bool preferAuxiliary = false, Entity usedBy = default)
    {
        foot = Entity.Null;
        if (use == LimbUse.None) return false;
        var feet = AllFeet(owner);
        if (feet.Length == 0) return false;

        if (preferIndex >= 0 && preferIndex < feet.Length && FreeFoot(feet[preferIndex]))
        {
            foot = feet[preferIndex];
            ClaimFoot(foot, use, usedBy);
            return true;
        }
        if (preferAuxiliary)
        {
            for (int i = 2; i < feet.Length; i++)
                if (FreeFoot(feet[i])) { foot = feet[i]; ClaimFoot(foot, use, usedBy); return true; }
            for (int i = 0; i < Math.Min(2, feet.Length); i++)
                if (FreeFoot(feet[i])) { foot = feet[i]; ClaimFoot(foot, use, usedBy); return true; }
            return false;
        }
        for (int i = 0; i < feet.Length; i++)
            if (FreeFoot(feet[i])) { foot = feet[i]; ClaimFoot(foot, use, usedBy); return true; }
        return false;
    }

    private static void ClaimFoot(Entity foot, LimbUse use, Entity usedBy)
    {
        ref var f = ref foot.Get<FootComponent>();
        f.InUse = use;
        f.UsedBy = usedBy;
    }

    public static void ReleaseFoot(Entity foot, LimbUse use)
    {
        if (!ValidFoot(foot)) return;
        ref var f = ref foot.Get<FootComponent>();
        if (use == LimbUse.None || f.InUse == use) { f.InUse = LimbUse.None; f.UsedBy = Entity.Null; }
    }

    public static void ReleaseAllFeet(Entity owner, LimbUse use)
    {
        foreach (var foot in AllFeet(owner)) ReleaseFoot(foot, use);
    }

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

    /// <summary>The next valid hand after <see cref="Active"/> (the hand X will switch to, and the cursor manipulator in hand-look mode).</summary>
    public static Entity NextActive(Entity owner)
    {
        var hands = All(owner);
        if (hands.Length < 2) return Entity.Null;
        var active = Active(owner);
        int at = Array.IndexOf(hands, active);
        if (at < 0) at = 0;
        for (int i = 1; i < hands.Length; i++)
        {
            var next = hands[(at + i) % hands.Length];
            if (Valid(next) && next != active) return next;
        }
        return Entity.Null;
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
            return SwitchToHand(owner, next);
        }
        return false;
    }

    public bool SwitchToHand(Entity owner, Entity next)
    {
        var hands = All(owner);
        if (hands.Length == 0 || !ActRules.CanAct(owner) || !Valid(next) || !hands.Contains(next)) return false;
        var previous = Active(owner);
        if (next == previous) return false;
        if (!owner.Has<ActiveHandComponent>()) AddComponent(owner, new ActiveHandComponent());
        owner.Get<ActiveHandComponent>().Hand = next;
        var changed = new ActiveHandChangedEvent(previous, next);
        EventBus.Raise(owner, ref changed);
        return true;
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
        ref var itemTx = ref item.Get<TransformComponent>();
        itemTx.Position = default;
        itemTx.Rotation = System.Numerics.Quaternion.Identity;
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
        // Always preserve the item's true world rotation when detaching from the hand (instead of snapping to local Identity).
        var turn = FABRIKSolverSystem.ComputeWorldRotation(item);
        foreach (var hand in All(owner))
            if (Held(hand) == item) hand.Get<HandComponent>().Held = Entity.Null;
        _hierarchy.DetachChild(parent, item);
        item.Get<TransformComponent>().Position = world.GetTranslation();
        item.Get<TransformComponent>().Rotation = turn;
        return true;
    }
}
