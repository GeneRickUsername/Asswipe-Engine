using System.Numerics;
using Asswipe.Engine.Components;

namespace Asswipe.Engine.Systems;

public sealed partial class TransformRecursionSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        world.System<TransformComponent>("TransformRecursionSystem")
            .Kind(Ecs.OnUpdate)
            .With<TransformDirtyComponent>()
            .Each((Entity entity, ref TransformComponent transform) =>
            {
                // Skip if an ancestor is also dirty. 
                // The ancestor's top-down traversal will process this child automatically.
                if (HasDirtyAncestor(entity))
                    return;

                // 1. Fetch parent world matrix (if parent exists)
                Matrix4x4 parentWorldMatrix = Matrix4x4.Identity;
                if (entity.Has(Ecs.ChildOf, Ecs.Wildcard))
                {
                    Entity parent = entity.Target(Ecs.ChildOf);
                    if (parent.Has<TransformComponent>())
                    {
                        // Safe to read parent's WorldMatrix (it is either clean or processed earlier)
                        parentWorldMatrix = parent.Get<TransformComponent>().WorldMatrix;
                    }
                }

                // 2. Descend down this entity's subtree
                UpdateSubtree(entity, ref transform, parentWorldMatrix);
            });
    }

    private bool HasDirtyAncestor(Entity entity)
    {
        Entity current = entity;
        while (current.Has(Ecs.ChildOf, Ecs.Wildcard))
        {
            current = current.Target(Ecs.ChildOf);
            if (current.Has<TransformDirtyComponent>())
                return true;
        }
        return false;
    }

    private void UpdateSubtree(Entity entity, ref TransformComponent transform, Matrix4x4 parentWorldMatrix)
    {
        // Calculate new World Matrix using parent's World Matrix
        transform.WorldMatrix = transform.LocalMatrix * parentWorldMatrix;

        // Clear dirty flag so this entity isn't re-processed in the current frame
        entity.Remove<TransformDirtyComponent>();

        // Propagate to all direct children recursively
        Matrix4x4 currentWorldMatrix = transform.WorldMatrix;
        entity.Children((Entity child) =>
        {
            if (!child.Has<TransformComponent>()) return;

            ref var childTransform = ref child.GetMut<TransformComponent>();
            UpdateSubtree(child, ref childTransform, currentWorldMatrix);
        });
    }
}