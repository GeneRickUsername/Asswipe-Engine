using Asswipe.Client.Components.Planet;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;

namespace Asswipe.Client.Systems.Vulkan;

public readonly struct TerrainBatchItem
{
    public readonly QuadtreeComponent Node;
    public readonly Entity PlanetEntity;
    public readonly PlanetComponent PlanetConfig;
    public readonly TransformComponent Transform;
    public readonly uint MeshId;

    public TerrainBatchItem(QuadtreeComponent node, Entity planetEntity, PlanetComponent planetConfig, TransformComponent transform, uint meshId)
    {
        Node = node;
        PlanetEntity = planetEntity;
        PlanetConfig = planetConfig;
        Transform = transform;
        MeshId = meshId;
    }
}

