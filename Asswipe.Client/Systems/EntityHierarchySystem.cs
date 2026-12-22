using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Events.Body;

namespace Asswipe.Client.Systems;

public sealed partial class EntityHierarchySystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // Routine hierarchy update logic if required per frame
    }

    /// <summary>
    /// Attaches a child entity to a specified parent entity, updating both component structures.
    /// </summary>
    public void AttachChild(Entity parent, Entity child)
    {
        if (parent == child || !Core.World.IsAlive(parent) || !Core.World.IsAlive(child))
            return;
        if (SkeletonHierarchy.TryGetParent(child, out var current) && current == parent) return;

        // 1. Handle pre-existing parent cleanup if child already had a parent
        if (child.Has<ParentComponent>())
        {
            Entity oldParent = child.Get<ParentComponent>().Parent;
            DetachChild(oldParent, child);
        }

        // 2. Assign ParentComponent to the child
        if (child.Has<ParentComponent>())
            SetComponent(child, new ParentComponent { Parent = parent });
        else
            AddComponent(child, new ParentComponent { Parent = parent });

        // 3. Register child inside parent's ChildrenComponent list
        if (parent.Has<ChildrenComponent>())
        {
            ref var childrenComp = ref Core.World.Get<ChildrenComponent>(parent);
            childrenComp.Entities ??= new List<Entity>();

            if (!childrenComp.Entities.Contains(child))
            {
                childrenComp.Entities.Add(child);
                SetComponent(parent, childrenComp);
            }
        }
        else
        {
            var newChildrenComp = new ChildrenComponent
            {
                Entities = new List<Entity> { child }
            };
            AddComponent(parent, newChildrenComp);
        }
        if (TryBody(parent, child, out var body))
        {
            SkeletonHierarchy.InvalidateBoneMap(body);
            var added = new BodyPartAttachedEvent(child, parent);
            EventBus.Raise(body, ref added);
        }
    }

    private static bool TryBody(Entity parent, Entity part, out Entity body)
    {
        body = parent;
        if (!part.Has<BoneComponent>() && !part.Has<HandComponent>()) return false;
        for (int depth = 0; depth < SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(body); depth++)
        {
            if (body.Has<BodyComponent>() || body.Has<HandsComponent>()) return true;
            if (!SkeletonHierarchy.TryGetParent(body, out body)) break;
        }
        return false;
    }

    /// <summary>
    /// Detaches a child entity from its parent entity, clearing relationship components safely.
    /// </summary>
    public void DetachChild(Entity parent, Entity child)
    {
        if (!child.IsAlive() || !child.Has<ParentComponent>() || child.Get<ParentComponent>().Parent != parent)
            return;
        bool anatomical = TryBody(parent, child, out var body);

        // 1. Remove ParentComponent from child
        if (child.Has<ParentComponent>())
            RemoveComponent<ParentComponent>(child);

        // 2. Remove child reference from parent's ChildrenComponent list
        if (Core.World.IsAlive(parent) && Core.World.Has<ChildrenComponent>(parent))
        {
            ref var childrenComp = ref Core.World.Get<ChildrenComponent>(parent);
            if (childrenComp.Entities != null)
            {
                childrenComp.Entities.Remove(child);

                // Optional: Clean up empty children collection component if desired
                if (childrenComp.Entities.Count == 0)
                    RemoveComponent<ChildrenComponent>(parent);
                else
                    SetComponent(parent, childrenComp);
            }
        }
        if (anatomical)
        {
            SkeletonHierarchy.InvalidateBoneMap(body);
            var removed = new BodyPartDetachedEvent(child, parent);
            EventBus.Raise(body, ref removed);
        }
    }

    /// <summary>
    /// Recursively performs an action across all direct and indirect children of an entity.
    /// </summary>
    public void TraverseSubtree(Entity entity, Action<Entity> action)
    {
        if (!Core.World.IsAlive(entity)) return;

        action(entity);

        if (entity.Has<ChildrenComponent>())
        {
            ref var childrenComp = ref entity.Get<ChildrenComponent>();
            if (childrenComp.Entities != null)
            {
                // Iterate over a copy or array snapshot if modifications occur during traversal
                foreach (var child in childrenComp.Entities.ToArray())
                {
                    TraverseSubtree(child, action);
                }
            }
        }
    }
}
