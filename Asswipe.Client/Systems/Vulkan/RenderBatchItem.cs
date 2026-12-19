using Silk.NET.Vulkan;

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

