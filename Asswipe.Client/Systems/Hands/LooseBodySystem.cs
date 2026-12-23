using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events;

namespace Asswipe.Client.Systems.Hands;

/// <summary>Items with a <see cref="LooseBodyComponent"/> are rigid bodies while nobody holds them.</summary>
public sealed class LooseBodySystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;

    /// <summary>Lets a loose item tumble from where it is. False if it isn't that kind, or on a server, which only knows items at rest.</summary>
    public bool TryLoosen(Entity item)
    {
        if (_network.IsConnected || !item.IsAlive() || !item.Has<LooseBodyComponent>()) return false;
        var body = item.Get<LooseBodyComponent>();
        AddComponent(item, new RigidBodyComponent
        {
            ShapeKind = RigidBodyShapeKind.Box, MotionKind = RigidBodyMotionKind.Dynamic, Dimensions = body.Dimensions, Mass = body.Mass
        });
        return true;
    }

    /// <summary>Takes an item out of the simulation (it was picked up).</summary>
    public void Still(Entity item)
    {
        if (!item.Has<LooseBodyComponent>() || !item.Has<RigidBodyComponent>()) return;
        // One the simulation has not taken in yet has no body to remove.
        if (item.Get<RigidBodyComponent>().IsCreated) RemoveComponent<RigidBodyComponent>(item);
        else Core.World.Remove<RigidBodyComponent>(item);
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev) => Still(ev.Entity);
}
