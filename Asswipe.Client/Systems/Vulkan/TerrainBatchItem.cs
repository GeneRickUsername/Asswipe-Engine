using System.Numerics;
using System.Runtime.InteropServices;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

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

