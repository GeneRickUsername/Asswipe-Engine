using Arch.Core.Extensions;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Events.Hands;

namespace Asswipe.Client.Systems.Hands;

public sealed class HandRegistrationSystem : EntitySystem
{
    [Event]
    public void OnSkeleton(ref ComponentAddedEvent ev)
    {
        if (ev.ComponentType != typeof(SkeletonComponent) || !ev.Entity.Has<HandRigComponent>()) return;
        var rig = ev.Entity;
        var config = rig.Get<HandRigComponent>();
        var bones = SkeletonHierarchy.BoneMap(rig);
        foreach (var name in config.Bones)
            if (bones.TryGetValue(name, out var bone) && !bone.Has<HandComponent>())
                AddComponent(bone, new HandComponent { Left = config.Left.Contains(name) });
        // Register primary feet (foot.L = [0], foot.R = [1]) for N-limb feet tracking.
        if (bones.TryGetValue("foot.L", out var footL) && !footL.Has<FootComponent>())
            AddComponent(footL, new FootComponent { Left = true });
        if (bones.TryGetValue("foot.R", out var footR) && !footR.Has<FootComponent>())
            AddComponent(footR, new FootComponent { Left = false });
        var attached = new BodyPartAttachedEvent(rig.Get<SkeletonComponent>().RootBone, rig);
        EventBus.Raise(rig, ref attached);
    }

    [Event]
    public void OnAttached(Entity body, ref BodyPartAttachedEvent ev)
    {
        var parts = new List<Entity>();
        SkeletonHierarchy.CollectSubtree(ev.Part, parts);
        var hands = body.Has<HandsComponent>() ? (body.Get<HandsComponent>().Hands ?? []).ToList() : [];
        hands.RemoveAll(h => !HandsSystem.Valid(h));
        foreach (var part in parts)
            if (part.Has<HandComponent>() && !hands.Contains(part)) hands.Add(part);
        if (hands.Count > 0)
        {
            // Canonical ordering: [0] = primary left, [1] = primary right, [2..N] = auxiliary grafted hands.
            hands = OrderLimbs(hands, h => h.Get<HandComponent>().Left);
            if (!body.Has<HandsComponent>()) AddComponent(body, new HandsComponent());
            body.Get<HandsComponent>().Hands = hands.ToArray();
            if (!body.Has<ActiveHandComponent>()) AddComponent(body, new ActiveHandComponent());
            if (!hands.Contains(body.Get<ActiveHandComponent>().Hand))
                body.Get<ActiveHandComponent>().Hand = hands.FirstOrDefault(h => !h.Get<HandComponent>().Left, hands[0]);
        }

        var feet = body.Has<FeetComponent>() ? (body.Get<FeetComponent>().Feet ?? []).ToList() : [];
        feet.RemoveAll(f => !HandsSystem.ValidFoot(f));
        foreach (var part in parts)
            if (part.Has<FootComponent>() && !feet.Contains(part)) feet.Add(part);
        if (feet.Count > 0)
        {
            feet = OrderLimbs(feet, f => f.Get<FootComponent>().Left);
            if (!body.Has<FeetComponent>()) AddComponent(body, new FeetComponent());
            body.Get<FeetComponent>().Feet = feet.ToArray();
        }
    }

    private static List<Entity> OrderLimbs(List<Entity> limbs, Func<Entity, bool> isLeft)
    {
        var ordered = new List<Entity>(limbs.Count);
        int leftIdx = limbs.FindIndex(l => isLeft(l));
        if (leftIdx >= 0) ordered.Add(limbs[leftIdx]);
        int rightIdx = limbs.FindIndex(l => !isLeft(l));
        if (rightIdx >= 0 && rightIdx != leftIdx) ordered.Add(limbs[rightIdx]);
        for (int i = 0; i < limbs.Count; i++)
            if (i != leftIdx && i != rightIdx) ordered.Add(limbs[i]);
        return ordered;
    }

    [Event]
    public void OnDetached(Entity<HandsComponent> body, ref BodyPartDetachedEvent ev)
    {
        var parts = new List<Entity>();
        SkeletonHierarchy.CollectSubtree(ev.Part, parts);
        var old = body.Comp.Hands ?? [];
        var keep = old.Where(h => SkeletonHierarchy.IsAlive(h) && !parts.Contains(h)).ToArray();
        body.Comp.Hands = keep;
        if (body.Owner.Has<ActiveHandComponent>() && !keep.Contains(body.Owner.Get<ActiveHandComponent>().Hand))
            body.Owner.Get<ActiveHandComponent>().Hand = keep.FirstOrDefault(Entity.Null);
        if (body.Owner.Has<FeetComponent>())
        {
            ref var feetComp = ref body.Owner.Get<FeetComponent>();
            feetComp.Feet = (feetComp.Feet ?? []).Where(f => SkeletonHierarchy.IsAlive(f) && !parts.Contains(f)).ToArray();
        }
        foreach (var hand in old)
        {
            if (!parts.Contains(hand) || !hand.Has<HandComponent>()) continue;
            var held = hand.Get<HandComponent>().Held;
            // A severed primary hand retains the child. Supporting hands on the other side let go.
            if (SkeletonHierarchy.TryGetParent(held, out var parent))
            {
                if (parts.Contains(parent))
                {
                    foreach (var remaining in keep)
                        if (remaining.Get<HandComponent>().Held == held) remaining.Get<HandComponent>().Held = Entity.Null;
                }
                else hand.Get<HandComponent>().Held = Entity.Null;
            }
            var removed = new HandRemovedEvent(hand, held);
            EventBus.Raise(body.Owner, ref removed);
        }
    }
}
