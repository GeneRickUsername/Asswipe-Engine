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

public readonly struct RenderBatchItem
{
    public readonly Entity Entity;
    public readonly string PipelineId;
    public readonly uint MeshId;
    public readonly DescriptorSet MaterialId;
    public readonly int Index;

    public RenderBatchItem(Entity entity, string pipelineId, uint meshId, DescriptorSet materialId, int index)
    {
        Entity = entity;
        PipelineId = pipelineId;
        MeshId = meshId;
        MaterialId = materialId;
        Index = index;
    }
}

