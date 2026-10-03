using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Bones;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Pipelines;

using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Systems.Vulkan;

public sealed partial class VulkanRenderSystem : EntitySystem
{
    private const int MaxInstancesPerBatch = 512; // SSBOs can handle much larger batches than push constants!

    public override void RegisterSystem(World world)
    {
        var engine = world.Get<EngineContext>();
        var vk = engine.Vk;
        var meshManager = engine.MeshManager;
        var materialManager = engine.MaterialManager;

        world.System<TransformComponent, RenderMeshComponent>("VulkanRenderPass")
            .Kind<RenderPipeline>()
            .Iter((Iter it, Span<TransformComponent> transforms, Span<RenderMeshComponent> meshComps) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                RenderFrameContextComponent ctx = world.Get<RenderFrameContextComponent>();
                if (ctx.MeshPipeline.Handle == 0 || ctx.MeshPipelineLayout.Handle == 0) return;

                CommandBuffer cmd = ctx.CommandBuffer;
                int count = it.Count();
                if (count == 0) return;

                unsafe
                {
                    // =========================================================================
                    // 1. UPDATE GLOBAL BONE SSBO (SET 1, BINDING 0)
                    // =========================================================================
                    uint currentBoneMatrixOffset = 0;
                    bool hasSkinnedMeshes = false;

                    // Fetch mapped SSBO memory for bone matrices from pass/frame context
                    // (Assuming ctx.GlobalBoneSsbo holds a mapped HostVisible/HostCoherent VkBuffer)
                    Span<Matrix4x4> mappedBoneSsbo = ctx.GlobalBoneSsbo.GetMappedSpan<Matrix4x4>();

                    for (int i = 0; i < count; i++)
                    {
                        Entity e = it.Entity(i);
                        if (e.Has<SkinnedMeshComponent>())
                        {
                            ref var skinned = ref e.GetMut<SkinnedMeshComponent>();
                            ReadOnlySpan<Matrix4x4> boneMatrices = skinned.FinalBoneMatrices;

                            if (boneMatrices.Length > 0)
                            {
                                // Store starting INDEX inside globalBones[] (not texel offset)
                                skinned.BoneTexelOffset = currentBoneMatrixOffset;

                                // Direct memory copy into SSBO
                                boneMatrices.CopyTo(mappedBoneSsbo.Slice((int)currentBoneMatrixOffset));

                                // Advance linear index offset by matrix count
                                currentBoneMatrixOffset += (uint)boneMatrices.Length;
                                hasSkinnedMeshes = true;
                            }
                        }
                    }

                    // =========================================================================
                    // 2. EXTRACT & SORT BATCH ITEMS
                    // =========================================================================
                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, ctx.MeshPipeline);

                    Span<RenderBatchItem> items = count <= 256
                        ? stackalloc RenderBatchItem[count]
                        : new RenderBatchItem[count];

                    for (int i = 0; i < count; i++)
                    {
                        Entity e = it.Entity(i);
                        uint meshId = meshComps[i].MeshId;
                        uint materialId = e.Has<MaterialComponent>() ? e.Get<MaterialComponent>().MaterialId : 0;
                        items[i] = new RenderBatchItem(e, meshId, materialId, i);
                    }

                    // Sort by MeshId then MaterialId
                    items.Sort((a, b) =>
                    {
                        int meshCompare = a.MeshId.CompareTo(b.MeshId);
                        return meshCompare != 0 ? meshCompare : a.MaterialId.CompareTo(b.MaterialId);
                    });

                    // =========================================================================
                    // 3. PROCESS INSTANCED BATCHES USING SSBOs
                    // =========================================================================
                    int batchStart = 0;

                    // Fetch mapped SSBO memory for instance batch data
                    Span<InstanceData> mappedInstanceSsbo = ctx.InstanceSsbo.GetMappedSpan<InstanceData>();

                    while (batchStart < count)
                    {
                        ref readonly var firstItem = ref items[batchStart];
                        VulkanMeshAsset? mesh = meshManager.GetMesh(firstItem.MeshId);

                        if (mesh == null)
                        {
                            batchStart++;
                            continue;
                        }

                        int batchSize = 0;
                        while (batchStart + batchSize < count && batchSize < MaxInstancesPerBatch)
                        {
                            ref readonly var nextItem = ref items[batchStart + batchSize];
                            if (nextItem.MeshId != firstItem.MeshId || nextItem.MaterialId != firstItem.MaterialId)
                                break;

                            Entity e = nextItem.Entity;
                            ref readonly var transform = ref transforms[nextItem.Index];

                            uint boneOffset = 0;
                            if (e.Has<SkinnedMeshComponent>())
                                boneOffset = e.Get<SkinnedMeshComponent>().BoneTexelOffset;

                            // Write directly to mapped SSBO memory for gl_InstanceIndex indexing
                            mappedInstanceSsbo[batchSize] = new InstanceData
                            {
                                WorldMatrix = transform.WorldMatrix,
                                BoneBufferOffset = boneOffset
                            };

                            batchSize++;
                        }

                        // A. Bind Vertex (Mesh Geometry) and Index Buffers
                        Buffer vBuffer = mesh.VertexBuffer;
                        ulong offset = 0;
                        vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                        vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);

                        // B. Bind SSBO Descriptor Sets
                        // Set 0: Instance SSBO (binding = 0)
                        // Set 1: Global Bone SSBO (binding = 0)
                        DescriptorSet* descriptorSets = stackalloc DescriptorSet[2];
                        descriptorSets[0] = ctx.InstanceSsboDescriptorSet;
                        descriptorSets[1] = ctx.GlobalBoneSsboDescriptorSet;

                        vk.CmdBindDescriptorSets(
                            cmd,
                            PipelineBindPoint.Graphics,
                            ctx.MeshPipelineLayout,
                            firstSet: 0,
                            descriptorSetCount: 2,
                            pDescriptorSets: descriptorSets,
                            dynamicOffsetCount: 0,
                            pDynamicOffsets: null
                        );

                        // C. Push View-Projection Matrix (64 bytes matching PushConstants struct in GLSL)
                        Matrix4x4 viewProj = ctx.ViewProjectionMatrix;
                        vk.CmdPushConstants(
                            cmd,
                            ctx.MeshPipelineLayout,
                            ShaderStageFlags.VertexBit,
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
                            firstInstance: 0
                        );

                        batchStart += batchSize;
                    }
                }
            });
    }
}

// Matches layout(std430) struct InstanceData in GLSL exactly (80 bytes)
[StructLayout(LayoutKind.Sequential)]
public struct InstanceData
{
    public Matrix4x4 WorldMatrix;     // 64 bytes
    public uint BoneBufferOffset;      // 4 bytes
    private readonly uint _padding0;  // 4 bytes
    private readonly uint _padding1;  // 4 bytes
    private readonly uint _padding2;  // 4 bytes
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