using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Visualizer;
using Asswipe.Shared.Network;

namespace Asswipe.Client.Systems;

public sealed partial class ClientEntityInspectorSystem : EntitySystem
{
    // Arch: Define a declarative QueryDescription for entities with a NetworkIdComponent
    private readonly QueryDescription _inspectorQueryDesc = new QueryDescription();

    // Wire to the PostPhysics phase as per your core execution schedule
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    public override void RegisterSystem()
    {
        // Arch queries are evaluated dynamically via world.Query using descriptions
    }

    public override void Update(float deltaTime)
    {
        if (!EngineMetrics.InspectorOpen) return;
        var selectedId = EngineMetrics.RequestedInspectorEntityId;
        var itemsById = new Dictionary<int, ClientEntityInspectorItem>();
        var childIds = new HashSet<int>();
        var parentToChildren = new Dictionary<int, List<int>>();

        Core.World.Query(in _inspectorQueryDesc, (Entity e) =>
        {
            var entityId = e.Id;
            var entityItem = new ClientEntityInspectorItem
            {
                EntityId = entityId,
                DisplayName = e.TryGet<NetworkIdComponent>(out var net)
                    ? $"Replicated Entity #{entityId} [NetId: {net.NetId.Id}]"
                    : $"Local Entity #{entityId}"
            };

            if (e.Has<ChildrenComponent>())
            {
                var childrenList = e.Get<ChildrenComponent>().Entities;
                if (childrenList != null && childrenList.Count > 0)
                {
                    var ids = new List<int>(childrenList.Count);
                    foreach (var child in childrenList)
                    {
                        if (child.IsAlive())
                        {
                            ids.Add(child.Id);
                            childIds.Add(child.Id);
                        }
                    }
                    if (ids.Count > 0)
                        parentToChildren[entityId] = ids;
                }
            }

            // Only run heavy reflection if this entity is selected!
            if (entityId == selectedId)
            {
                var components = EntityComponentHelper.InspectComponents(e);
                foreach (var comp in components)
                {
                    entityItem.Components.Add(comp);
                }
            }

            itemsById[entityId] = entityItem;
        });

        // Wire parent -> child references
        foreach (var (parentId, children) in parentToChildren)
        {
            if (!itemsById.TryGetValue(parentId, out var parentItem)) continue;

            foreach (var childId in children)
            {
                if (itemsById.TryGetValue(childId, out var childItem))
                {
                    parentItem.Children.Add(childItem);
                }
            }
        }

        // Top-level list only contains root entities (not listed as a child of another entity)
        var rootInspectorList = new List<ClientEntityInspectorItem>();
        foreach (var (id, item) in itemsById)
        {
            if (!childIds.Contains(id))
            {
                rootInspectorList.Add(item);
            }
        }

        EngineMetrics.SetInspectorEntities(rootInspectorList);
    }
}

