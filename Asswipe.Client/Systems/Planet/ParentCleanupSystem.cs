using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;

namespace Asswipe.Systems.Planet;

public sealed partial class ParentCleanupSystem : EntitySystem
{
    public override void RegisterSystem() { }

    [Event]
    public void OnEntityBeforeDeleted(ref EntityBeforeDeletedEvent ev)
    {
        // =====================================================================
        // 1. CASCADE DOWN: If this entity has children, delete them too
        // =====================================================================
        if (ev.Entity.Has<ChildrenComponent>())
        {
            ref var childrenComp = ref ev.Entity.Get<ChildrenComponent>();
            if (childrenComp.Entities != null)
            {
                // Snapshot the list to prevent collection modification errors during iteration
                foreach (var child in childrenComp.Entities.ToArray())
                {
                    if (child.IsAlive())
                    {
                        // Despawning the child fires its own EntityBeforeDeletedEvent, 
                        // automatically triggering recursion for any sub-children/colliders!
                        DespawnEntity(child);
                    }
                }
            }
        }

        // =====================================================================
        // 2. REMOVE FROM PARENT: If this entity has a parent, remove itself from its list
        // =====================================================================
        if (ev.Entity.Has<ParentComponent>())
        {
            ref var parentComp = ref ev.Entity.Get<ParentComponent>();
            Entity parentEntity = parentComp.Parent; // Adjust property name if your ParentComponent uses a different field (e.g., .Entity)

            if (parentEntity.IsAlive() && parentEntity.Has<ChildrenComponent>())
            {
                ref var parentChildren = ref parentEntity.Get<ChildrenComponent>();
                parentChildren.Entities?.Remove(ev.Entity);
            }
        }
    }

    public override void Update(float deltaTime) { }
}