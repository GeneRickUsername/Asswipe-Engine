using System.Numerics;
using Asswipe.Engine.Components;

namespace Asswipe.Engine.Systems;

public sealed partial class TransformRecursionSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        // 1. Filter using .With<TransformDirtyComponent>()
        // 2. Omit 'TransformDirtyComponent' from the .Each(...) signature
        world.System<TransformComponent>("TransformRecursionSystem")
            .Kind(Ecs.OnUpdate)
            .With<TransformDirtyComponent>()       // Tag filter
            .Without(Ecs.ChildOf, Ecs.Wildcard)    // Root entities only
            .Each((Entity entity, ref TransformComponent transform) =>
            {
                transform.WorldMatrix = transform.LocalMatrix;
                PropagateToChildren(entity, transform.WorldMatrix);
                entity.Remove<TransformDirtyComponent>();
            });
    }

    private void PropagateToChildren(Entity parent, Matrix4x4 parentWorldMatrix)
    {
        parent.Children((Entity child) =>
        {
            if (!child.Has<TransformComponent>()) return;

            ref var childTransform = ref child.GetMut<TransformComponent>();
            childTransform.WorldMatrix = childTransform.LocalMatrix * parentWorldMatrix;

            child.Remove<TransformDirtyComponent>();

            PropagateToChildren(child, childTransform.WorldMatrix);
        });
    }
}