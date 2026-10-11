using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Bones;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Passes;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Asswipe.Engine.Pipelines;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Systems.Vulkan;

public sealed partial class VulkanRenderSystem : EntitySystem
{
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private VulkanMaterialManager _material = default!;
    [Dependency] private VulkanMeshManager _mesh = default!;
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private DeferredRenderPass _deferred = default!;
    [Dependency] private GBufferRenderPass _gbuffer = default!;
    [Dependency] private ShadowRenderPass _shadow = default!;

    private const int MaxInstancesPerBatch = 512;
    private Query<RenderMeshComponent, TransformComponent> _renderQuery = default!;

    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        // Cache the query once during system registration
        _renderQuery = world.Query<RenderMeshComponent, TransformComponent>();

        world.System("VulkanRenderPass")
            .Kind<RenderPipeline>()
            .Run((Iter it) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                ref var ctx = ref world.GetMut<RenderFrameContextComponent>();
                CommandBuffer cmd = ctx.CommandBuffer;

                unsafe
                {
                    // =========================================================================
                    // 1. UPDATE BONES & COLLECT / HIERARCHICALLY SORT BATCH ITEMS VIA QUERY
                    // =========================================================================
                    uint currentBoneMatrixOffset = 0;
                    List<RenderBatchItem> items = new();

                    _renderQuery.Each((Entity e, ref RenderMeshComponent meshComp, ref TransformComponent transform) =>
                    {
                        uint meshId = meshComp.MeshId;
                        if (_mesh.GetMesh(meshId) == null) return;

                        // Update bones if entity is skinned (fetching mapped span inline avoids ref struct capture errors)
                        if (e.Has<SkinnedMeshComponent>())
                        {
                            ref var skinned = ref e.GetMut<SkinnedMeshComponent>();
                            ReadOnlySpan<Matrix4x4> boneMatrices = skinned.FinalBoneMatrices;

                            if (boneMatrices.Length > 0)
                            {
                                skinned.BoneTexelOffset = currentBoneMatrixOffset;
                                boneMatrices.CopyTo(_gbuffer.GlobalBoneSsbo.GetMappedSpan<Matrix4x4>().Slice((int)currentBoneMatrixOffset));
                                currentBoneMatrixOffset += (uint)boneMatrices.Length;
                            }
                        }

                        uint materialId = e.Has<MaterialComponent>() ? e.Get<MaterialComponent>().MaterialId : 0;
                        string pipelineId = "gbuffer"; // Default pipeline fallback

                        items.Add(new RenderBatchItem(e, pipelineId, meshId, materialId, items.Count));
                    });

                    if (items.Count == 0) return;

                    // Sort items by Shader/Pipeline ID -> Material ID -> Mesh ID
                    items.Sort((a, b) =>
                    {
                        int shaderCompare = string.Compare(a.PipelineId, b.PipelineId, StringComparison.Ordinal);
                        if (shaderCompare != 0) return shaderCompare;

                        int materialCompare = a.MaterialId.CompareTo(b.MaterialId);
                        if (materialCompare != 0) return materialCompare;

                        return a.MeshId.CompareTo(b.MeshId);
                    });

                    // =========================================================================
                    // 2. BEGIN G-BUFFER RENDERING PASS
                    // =========================================================================
                    Format depthFormat = _deferred.DepthTarget.Format;
                    ImageAspectFlags aspect = FoxPipelineFactory.GetDepthAspectFlags(depthFormat);

                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT0.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT1.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT2.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.DepthTarget.Image, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal, aspect);

                    RenderingAttachmentInfo* attachments = stackalloc RenderingAttachmentInfo[3];
                    ClearValue clearValue = new() { Color = new ClearColorValue(0f, 0f, 0f, 0f) };

                    attachments[0] = CreateAttachmentInfo(_deferred.GBufferRT0.ImageView, ImageLayout.ColorAttachmentOptimal, clearValue);
                    attachments[1] = CreateAttachmentInfo(_deferred.GBufferRT1.ImageView, ImageLayout.ColorAttachmentOptimal, clearValue);
                    attachments[2] = CreateAttachmentInfo(_deferred.GBufferRT2.ImageView, ImageLayout.ColorAttachmentOptimal, clearValue);

                    RenderingAttachmentInfo depthAttachment = new()
                    {
                        SType = StructureType.RenderingAttachmentInfo,
                        ImageView = _deferred.DepthTarget.ImageView,
                        ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                        LoadOp = AttachmentLoadOp.Clear,
                        StoreOp = AttachmentStoreOp.Store,
                        ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
                    };

                    RenderingInfo gbufferPassInfo = new()
                    {
                        SType = StructureType.RenderingInfo,
                        RenderArea = new Rect2D { Extent = engine.PrimaryTarget.Swapchain.Extent },
                        LayerCount = 1,
                        ColorAttachmentCount = 3,
                        PColorAttachments = attachments,
                        PDepthAttachment = &depthAttachment
                    };

                    _vulkan.Vk.CmdBeginRendering(cmd, &gbufferPassInfo);

                    // =========================================================================
                    // 3. PROCESS GBUFFER INSTANCED BATCHES
                    // =========================================================================
                    int batchStart = 0;
                    Span<InstanceData> mappedInstanceSsbo = _gbuffer.InstanceSsbo.GetMappedSpan<InstanceData>();
                    string currentPipelineId = string.Empty;
                    VulkanPipelineBuilder? currentPipeline = null;
                    var itemSpan = CollectionsMarshal.AsSpan(items);

                    while (batchStart < items.Count)
                    {
                        ref readonly var firstItem = ref itemSpan[batchStart];

                        if (firstItem.PipelineId != currentPipelineId)
                        {
                            currentPipelineId = firstItem.PipelineId;
                            currentPipeline = _pipeline.GetPipeline(currentPipelineId);
                            _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, currentPipeline.Pipeline);
                        }

                        VulkanMeshAsset mesh = _mesh.GetMesh(firstItem.MeshId)!;

                        int batchSize = 0;
                        while (batchStart + batchSize < items.Count && batchSize < MaxInstancesPerBatch)
                        {
                            ref readonly var nextItem = ref itemSpan[batchStart + batchSize];
                            if (nextItem.PipelineId != firstItem.PipelineId ||
                                nextItem.MaterialId != firstItem.MaterialId ||
                                nextItem.MeshId != firstItem.MeshId)
                                break;

                            Entity e = nextItem.Entity;
                            ref readonly var transform = ref e.Get<TransformComponent>();

                            uint boneOffset = 0;
                            if (e.Has<SkinnedMeshComponent>())
                                boneOffset = e.Get<SkinnedMeshComponent>().BoneTexelOffset;

                            mappedInstanceSsbo[(int)(ctx.GlobalInstanceOffset + batchSize)] = new InstanceData
                            {
                                WorldMatrix = transform.WorldMatrix.ToFloat(),
                                BoneBufferOffset = boneOffset
                            };
                            batchSize++;
                        }

                        Buffer vBuffer = mesh.VertexBuffer;
                        ulong offset = 0;
                        _vulkan.Vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                        _vulkan.Vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);

                        DescriptorSet* descriptorSets = stackalloc DescriptorSet[2];
                        descriptorSets[0] = _material.DefaultMaterialDescriptorSet;
                        descriptorSets[1] = _gbuffer.SkinningDescriptorSet;

                        _vulkan.Vk.CmdBindDescriptorSets(
                            cmd,
                            PipelineBindPoint.Graphics,
                            currentPipeline!.PipelineLayout,
                            firstSet: 0,
                            descriptorSetCount: 2,
                            pDescriptorSets: descriptorSets,
                            dynamicOffsetCount: 0,
                            pDynamicOffsets: null
                        );

                        Matrix4x4 viewProj = ctx.ViewProjectionMatrix;
                        _vulkan.Vk.CmdPushConstants(
                            cmd,
                            currentPipeline.PipelineLayout,
                            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                            0,
                            (uint)sizeof(Matrix4x4),
                            &viewProj
                        );

                        _vulkan.Vk.CmdDrawIndexed(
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

                    _vulkan.Vk.CmdEndRendering(cmd);

                    // =========================================================================
                    // 4. PROCESS POST-PROCESS / LIGHTING PASSES
                    // =========================================================================
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT0.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT1.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT2.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.DepthTarget.Image, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, aspect);

                    var swapchain = engine.PrimaryTarget.Swapchain;
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);

                    RenderingAttachmentInfo lightingAttachment = CreateAttachmentInfo(
                        swapchain.SwapchainImageViews[swapchain.ImageIndex],
                        ImageLayout.ColorAttachmentOptimal,
                        new ClearValue { Color = new ClearColorValue(0f, 0f, 0f, 1f) }
                    );

                    RenderingInfo lightingPassInfo = new()
                    {
                        SType = StructureType.RenderingInfo,
                        RenderArea = new Rect2D { Extent = swapchain.Extent },
                        LayerCount = 1,
                        ColorAttachmentCount = 1,
                        PColorAttachments = &lightingAttachment
                    };

                    _vulkan.Vk.CmdBeginRendering(cmd, &lightingPassInfo);

                    var lightingPipeline = _pipeline.GetPipeline("deferred_lighting");
                    _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, lightingPipeline.Pipeline);

                    DescriptorSet* lightingSets = stackalloc DescriptorSet[2];
                    lightingSets[0] = _deferred.DescriptorSet;
                    lightingSets[1] = _shadow.ShadowDescriptorSets[swapchain.CurrentFrame];

                    _vulkan.Vk.CmdBindDescriptorSets(
                        cmd,
                        PipelineBindPoint.Graphics,
                        lightingPipeline.PipelineLayout,
                        0,
                        2,
                        lightingSets,
                        0,
                        null
                    );

                    fixed (DeferredLightingPushConstants* pushData = &ctx.DeferredLightingPushConstants)
                    {
                        _vulkan.Vk.CmdPushConstants(
                            cmd,
                            lightingPipeline.PipelineLayout,
                            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                            0,
                            (uint)sizeof(DeferredLightingPushConstants),
                            pushData
                        );
                    }

                    _vulkan.Vk.CmdDraw(cmd, 3, 1, 0, 0);
                    _vulkan.Vk.CmdEndRendering(cmd);
                }
            });
    }

    private static RenderingAttachmentInfo CreateAttachmentInfo(ImageView view, ImageLayout layout, ClearValue clear)
        => new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clear };
}

public readonly struct RenderBatchItem
{
    public readonly Entity Entity;
    public readonly string PipelineId;
    public readonly uint MeshId;
    public readonly uint MaterialId;
    public readonly int Index;

    public RenderBatchItem(Entity entity, string pipelineId, uint meshId, uint materialId, int index)
    {
        Entity = entity;
        PipelineId = pipelineId;
        MeshId = meshId;
        MaterialId = materialId;
        Index = index;
    }
}