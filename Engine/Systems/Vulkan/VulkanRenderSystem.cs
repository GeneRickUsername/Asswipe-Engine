using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Bones;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Pipelines;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Systems.Vulkan;

public sealed partial class VulkanRenderSystem : EntitySystem
{
    private const int MaxInstancesPerBatch = 512;

    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        var vk = engine.Vulkan.Vk;
        var meshManager = engine.MeshManager;
        var materialManager = engine.MaterialManager;
        var pipeline = engine.PipelineManager.GBufferPipelineBuilder;

        world.System<RenderMeshComponent, TransformComponent>("VulkanRenderPass")
            .Kind<RenderPipeline>()
            .Iter((Iter it, Span<RenderMeshComponent> meshComps, Span<TransformComponent> transforms) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                ref var ctx = ref world.GetMut<RenderFrameContextComponent>();
                if (pipeline.Pipeline.Handle == 0 || pipeline.PipelineLayout.Handle == 0) return;

                CommandBuffer cmd = ctx.CommandBuffer;
                int count = it.Count();
                if (count == 0) return;

                unsafe
                {
                    // =========================================================================
                    // 1. UPDATE GLOBAL BONE SSBO (SET 1, BINDING 0)
                    // =========================================================================
                    uint currentBoneMatrixOffset = 0;
                    Span<Matrix4x4> mappedBoneSsbo = engine.GBufferPass.GlobalBoneSsbo.GetMappedSpan<Matrix4x4>();

                    for (int i = 0; i < count; i++)
                    {
                        Entity e = it.Entity(i);
                        if (e.Has<SkinnedMeshComponent>())
                        {
                            ref var skinned = ref e.GetMut<SkinnedMeshComponent>();
                            ReadOnlySpan<Matrix4x4> boneMatrices = skinned.FinalBoneMatrices;

                            if (boneMatrices.Length > 0)
                            {
                                skinned.BoneTexelOffset = currentBoneMatrixOffset;
                                boneMatrices.CopyTo(mappedBoneSsbo.Slice((int)currentBoneMatrixOffset));
                                currentBoneMatrixOffset += (uint)boneMatrices.Length;
                            }
                        }
                    }

                    // =========================================================================
                    // 2. EXTRACT & SORT BATCH ITEMS
                    // =========================================================================
                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);

                    Span<RenderBatchItem> items = count <= 256
                        ? stackalloc RenderBatchItem[count]
                        : new RenderBatchItem[count];

                    int validItemCount = 0;
                    for (int i = 0; i < count; i++)
                    {
                        Entity e = it.Entity(i);
                        uint meshId = meshComps[i].MeshId;

                        // Verify mesh exists before adding to render list
                        if (meshManager.GetMesh(meshId) == null) continue;

                        uint materialId = e.Has<MaterialComponent>() ? e.Get<MaterialComponent>().MaterialId : 0;
                        items[validItemCount++] = new RenderBatchItem(e, meshId, materialId, i);
                    }

                    if (validItemCount == 0) return;

                    // Sort valid items by MeshId then MaterialId
                    Span<RenderBatchItem> validItems = items.Slice(0, validItemCount);
                    validItems.Sort((a, b) =>
                    {
                        int meshCompare = a.MeshId.CompareTo(b.MeshId);
                        return meshCompare != 0 ? meshCompare : a.MaterialId.CompareTo(b.MaterialId);
                    });

                    // =========================================================================
                    // 3. PROCESS INSTANCED BATCHES USING SSBOs
                    // =========================================================================
                    int batchStart = 0;
                    Span<InstanceData> mappedInstanceSsbo = engine.GBufferPass.InstanceSsbo.GetMappedSpan<InstanceData>();

                    while (batchStart < validItemCount)
                    {
                        ref readonly var firstItem = ref validItems[batchStart];
                        VulkanMeshAsset mesh = meshManager.GetMesh(firstItem.MeshId)!;

                        int batchSize = 0;
                        while (batchStart + batchSize < validItemCount && batchSize < MaxInstancesPerBatch)
                        {
                            ref readonly var nextItem = ref validItems[batchStart + batchSize];
                            if (nextItem.MeshId != firstItem.MeshId || nextItem.MaterialId != firstItem.MaterialId)
                                break;

                            Entity e = nextItem.Entity;

                            // Safe transform retrieval directly from entity context
                            ref readonly var transform = ref e.Get<TransformComponent>();

                            uint boneOffset = 0;
                            if (e.Has<SkinnedMeshComponent>())
                                boneOffset = e.Get<SkinnedMeshComponent>().BoneTexelOffset;

                            // Write to global instance SSBO offset
                            mappedInstanceSsbo[(int)(ctx.GlobalInstanceOffset + batchSize)] = new InstanceData
                            {
                                WorldMatrix = transform.WorldMatrix.ToFloat(),
                                BoneBufferOffset = boneOffset
                            };
                            batchSize++;
                        }

                        // A. Bind Vertex and Index Buffers
                        Buffer vBuffer = mesh.VertexBuffer;
                        ulong offset = 0;
                        vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                        vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);

                        // B. Bind Descriptor Sets
                        DescriptorSet* descriptorSets = stackalloc DescriptorSet[2];
                        descriptorSets[0] = engine.MaterialManager.DefaultMaterialDescriptorSet;
                        descriptorSets[1] = engine.GBufferPass.SkinningDescriptorSet;

                        vk.CmdBindDescriptorSets(
                            cmd,
                            PipelineBindPoint.Graphics,
                            pipeline.PipelineLayout,
                            firstSet: 0,
                            descriptorSetCount: 2,
                            pDescriptorSets: descriptorSets,
                            dynamicOffsetCount: 0,
                            pDynamicOffsets: null
                        );

                        // C. Push View-Projection Matrix
                        Matrix4x4 viewProj = ctx.ViewProjectionMatrix;
                        vk.CmdPushConstants(
                            cmd,
                            pipeline.PipelineLayout,
                            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                            0,
                            (uint)sizeof(Matrix4x4),
                            &viewProj
                        );

                        // D. Record Instanced Draw Call
                        vk.CmdDrawIndexed(
                            cmd,
                            indexCount: mesh.IndexCount,
                            instanceCount: (uint)batchSize,
                            firstIndex: 0,
                            vertexOffset: 0,
                            firstInstance: ctx.GlobalInstanceOffset
                        );

                        ctx.GlobalInstanceOffset += (uint)batchSize;
                        batchStart += batchSize;
                    }
                }
            });
    }
}

public readonly struct RenderBatchItem
{
    public readonly Entity Entity;
    public readonly uint MeshId;
    public readonly uint MaterialId;
    public readonly int Index;

    public RenderBatchItem(Entity entity, uint meshId, uint materialId, int index)
    {
        Entity = entity;
        MeshId = meshId;
        MaterialId = materialId;
        Index = index;
    }
}