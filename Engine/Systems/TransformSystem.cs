using System.Numerics;
using Asswipe.Engine.Components;

namespace Asswipe.Engine.Systems;

public sealed partial class TransformSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        // Ensure TransformSystem executes BEFORE rendering
        world.System<TransformComponent>("RootTransformSystem")
            .Kind(Ecs.OnUpdate)
            .Without(Ecs.ChildOf, Ecs.Wildcard)
            .Each((Entity entity, ref TransformComponent transform) =>
            {
                // Root World Matrix = Root Local Matrix
                transform.WorldMatrix = transform.LocalMatrix;

                // Propagate transform matrix recursively to children
                PropagateToChildren(entity, transform.WorldMatrix);
            });
    }

    private void PropagateToChildren(Entity parent, Matrix4x4 parentWorldMatrix)
    {
        // Flecs native child iterator
        parent.Children((Entity child) =>
        {
            if (!child.Has<TransformComponent>()) return;

            // Retrieve child transform
            var childTransform = child.Get<TransformComponent>();

            // Matrix multiplication order: Local * ParentWorld
            childTransform.WorldMatrix = childTransform.LocalMatrix * parentWorldMatrix;

            // Commit updated struct back to Flecs entity
            child.Set(childTransform);

            // Continue recursion down the tree
            PropagateToChildren(child, childTransform.WorldMatrix);
        });
    }
}