using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems;

/// <summary>
/// Recomputes <see cref="TransformComponent.WorldMatrix"/> for every entity tagged with <see cref="TransformDirtyComponent"/>
/// and its whole subtree (via <see cref="ChildrenComponent"/>), then clears the tags.
///
/// Dirty entities are collected first and the tags removed last. Removing a component moves the entity to another
/// archetype, and Arch fills the hole it leaves with another entity, so any <c>ref TransformComponent</c> held across that
/// call (or across a <see cref="EntitySystem.SetComponent{T}"/>, whose event used to re-tag children as dirty) silently points
/// at a different entity's data. The old version read the parent world matrix for the children back through such a ref,
/// so whole subtrees (e.g. every bone of a skeleton) were propagated from another entity's matrix.
/// WorldMatrix is derived data, so it is written in place without a ComponentSetEvent.
/// </summary>
public sealed partial class TransformRecursionSystem : EntitySystem
{
    private readonly QueryDescription _transformQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, TransformDirtyComponent>();

    private readonly List<Entity> _dirty = new();

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        _dirty.Clear();
        Core.World.Query(in _transformQueryDesc, (Entity entity) => _dirty.Add(entity));
        if (_dirty.Count == 0) return;

        foreach (var entity in _dirty)
        {
            if (!SkeletonHierarchy.IsAlive(entity) || !entity.Has<TransformComponent>())
                continue;

            // A dirty ancestor's pass covers this entity (tags are still in place, so this check is reliable).
            if (HasDirtyAncestor(entity))
                continue;

            Matrix4X4<double> parentWorld = Matrix4X4<double>.Identity;
            if (SkeletonHierarchy.TryGetParent(entity, out Entity parent) && parent.Has<TransformComponent>())
                parentWorld = parent.Get<TransformComponent>().WorldMatrix;

            SkeletonHierarchy.PropagateWorldMatrices(entity, parentWorld);
        }

        // Structural changes only after every matrix has been written.
        foreach (var entity in _dirty)
        {
            if (SkeletonHierarchy.IsAlive(entity) && entity.Has<TransformDirtyComponent>())
                RemoveComponent<TransformDirtyComponent>(entity);
        }
    }

    private static bool HasDirtyAncestor(Entity entity)
    {
        Entity current = entity;
        for (int depth = 0; depth <= SkeletonHierarchy.MaxDepth; depth++)
        {
            if (!SkeletonHierarchy.TryGetParent(current, out Entity parent))
                return false;

            if (parent.Has<TransformDirtyComponent>())
                return true;

            current = parent;
        }
        return false;
    }
}
