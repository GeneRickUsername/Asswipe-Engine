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
    private const int MaxInstancesPerBatch = 128; // Push constant alignment safety limit
    private const int BoneTextureWidth = 1024;    // Must match GBufferRenderPass texture size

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
                    // 1. UPDATE BONE PALETTE TEXTURE (CPU/COMPUTE -> STAGING BUFFER)
                    // =========================================================================
                    uint currentTexelOffset = 0;

                    // Allocate CPU pixel buffer formatted as RGBA32F (Vector4 per texel)
                    // 1024x1024 texels max room per frame
                    Span<Vector4> boneTextureData = stackalloc Vector4[BoneTextureWidth * 32];
                    bool hasSkinnedMeshes = false;

                    for (int i = 0; i < count; i++)
                    {
                        Entity e = it.Entity(i);
                        if (e.Has<SkinnedMeshComponent>())
                        {
                            ref var skinned = ref e.GetMut<SkinnedMeshComponent>();
                            ReadOnlySpan<Matrix4x4> boneMatrices = skinned.FinalBoneMatrices;

                            if (boneMatrices.Length > 0)
                            {
                                // Store starting offset for shader texelFetch
                                skinned.BoneTexelOffset = currentTexelOffset;

                                // Pack matrix data into RGBA32F texels (4 texels per matrix)
                                BoneTextureUploader.PackBoneMatrices(
                                    boneTextureData,
                                    currentTexelOffset,
                                    boneMatrices
                                );

                                // Advance linear offset: Each bone matrix consumes 4 texels
                                currentTexelOffset += (uint)(boneMatrices.Length * 4);
                                hasSkinnedMeshes = true;
                            }
                        }
                    }

                    // Optional: If bone data was updated, flush memory/staging buffer to GPU Bone Texture here
                    if (hasSkinnedMeshes && engine.Engine.GBufferPass != null)
                    {
                         //engine.Engine.GBufferPass.BoneTexture.UpdateData(boneTextureData);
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

                    // Sort by MeshId then MaterialId to form contiguous instanced draws
                    items.Sort((a, b) =>
                    {
                        int meshCompare = a.MeshId.CompareTo(b.MeshId);
                        return meshCompare != 0 ? meshCompare : a.MaterialId.CompareTo(b.MaterialId);
                    });

                    // =========================================================================
                    // 3. PROCESS INSTANCED BATCHES
                    // =========================================================================
                    int batchStart = 0;
                    Span<InstanceData> instanceDataBuffer = stackalloc InstanceData[MaxInstancesPerBatch];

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

                            // Extract skeletal bone texel offset if component exists
                            uint boneOffset = 0;
                            if (e.Has<SkinnedMeshComponent>())
                                boneOffset = e.Get<SkinnedMeshComponent>().BoneTexelOffset;

                            instanceDataBuffer[batchSize] = new InstanceData
                            {
                                WorldMatrix = transform.WorldMatrix,
                                BoneBufferOffset = boneOffset
                            };

                            batchSize++;
                        }

                        // A. Bind Vertex and Index Buffers
                        Buffer vBuffer = mesh.VertexBuffer;
                        ulong offset = 0;
                        vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                        vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);

                        // B. Bind Material Set (Set 0) & Bone Texture Set (Set 1)
                        DescriptorSet currentMaterialSet = materialManager.DefaultMaterialDescriptorSet;
                        if (firstItem.MaterialId != 0)
                        {
                            VulkanMaterialAsset? matAsset = materialManager.Get(firstItem.MaterialId);
                            if (matAsset != null)
                                currentMaterialSet = matAsset.MaterialDescriptorSet;
                        }

                        DescriptorSet boneDescriptorSet = engine.Engine.GBufferPass != null
                            ? engine.Engine.GBufferPass.BoneDescriptorSet
                            : materialManager.DefaultBoneDescriptorSet;

                        DescriptorSet* descriptorSets = stackalloc DescriptorSet[2];
                        descriptorSets[0] = currentMaterialSet;   // Set 0: Material Textures
                        descriptorSets[1] = boneDescriptorSet;    // Set 1: Bone Sampler2D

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

                        // C. Push Instance Data & Record Draw Command
                        fixed (InstanceData* instancePtr = instanceDataBuffer)
                        {
                            uint pushSize = (uint)(sizeof(InstanceData) * batchSize);
                            vk.CmdPushConstants(
                                cmd,
                                ctx.MeshPipelineLayout,
                                ShaderStageFlags.VertexBit,
                                0,
                                pushSize,
                                instancePtr
                            );

                            vk.CmdDrawIndexed(
                                cmd,
                                indexCount: mesh.IndexCount,
                                instanceCount: (uint)batchSize,
                                firstIndex: 0,
                                vertexOffset: 0,
                                firstInstance: 0
                            );
                        }

                        batchStart += batchSize;
                    }
                }
            });
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct InstanceData
{
    public Matrix4x4 WorldMatrix;
    public uint BoneBufferOffset;       // Texel offset inside u_BoneTexture
    private readonly Vector3 _padding;  // 16-byte std140/GLSL alignment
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