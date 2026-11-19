using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems;

public sealed partial class TransformRecursionSystem : EntitySystem
{
    // Arch: Declarative query description matching entities with a transform and dirty flag
    private readonly QueryDescription _transformQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, TransformDirtyComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _transformQueryDesc, (Entity entity, ref TransformComponent transform) =>
        {
            // Skip if an ancestor is also dirty. 
            // The ancestor's top-down traversal will process this child automatically.
            if (HasDirtyAncestor(entity))
                return;

            // 1. Fetch parent world matrix (if parent exists via explicit ParentComponent)
            Matrix4X4<double> parentWorldMatrix = Matrix4X4<double>.Identity;
            if (entity.Has<ParentComponent>())
            {
                Entity parent = entity.Get<ParentComponent>().Parent;
                if (parent.IsAlive() && parent.Has<TransformComponent>())
                {
                    // Safe to read parent's WorldMatrix (it is either clean or processed earlier)
                    parentWorldMatrix = parent.Get<TransformComponent>().WorldMatrix;
                }
            }

            // 2. Descend down this entity's subtree recursively
            UpdateSubtree(entity, ref transform, parentWorldMatrix);
        });
    }

    private static bool HasDirtyAncestor(Entity entity)
    {
        Entity current = entity;
        while (current.Has<ParentComponent>())
        {
            current = current.Get<ParentComponent>().Parent;
            if (!current.IsAlive()) break;

            if (current.Has<TransformDirtyComponent>())
                return true;
        }
        return false;
    }

    private void UpdateSubtree(Entity entity, ref TransformComponent transform, Matrix4X4<double> parentWorldMatrix)
    {
        // Calculate new World Matrix using parent's World Matrix
        transform.WorldMatrix = transform.LocalMatrix * parentWorldMatrix;
        SetComponent(entity, transform);

        // Clear dirty flag so this entity isn't re-processed in the current frame
        if (entity.Has<TransformDirtyComponent>())
            RemoveComponent<TransformDirtyComponent>(entity);

        // Propagate to all direct children recursively using ChildrenComponent
        Matrix4X4<double> currentWorldMatrix = transform.WorldMatrix;
        if (entity.Has<ChildrenComponent>())
        {
            ref var childrenComp = ref entity.Get<ChildrenComponent>();
            if (childrenComp.Entities != null)
            {
                foreach (var child in childrenComp.Entities)
                {
                    if (!child.IsAlive() || !child.Has<TransformComponent>()) continue;

                    ref var childTransform = ref child.Get<TransformComponent>();
                    UpdateSubtree(child, ref childTransform, currentWorldMatrix);
                }
            }
        }
    }
}