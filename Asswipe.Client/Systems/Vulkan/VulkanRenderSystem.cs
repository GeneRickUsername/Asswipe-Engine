using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Components.Context;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Components.Planet;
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
using Asswipe.Shared.Pipelines;
using Asswipe.Shared.Prototypes;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Systems.Vulkan;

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
    private Query<RenderTerrainComponent, QuadtreeComponent, TerrainChunkComponent, TransformComponent> _terrainQuery = default!;

    public override void RegisterSystem()
    {
        // Cache the query once during system registration
        _renderQuery = World.Query<RenderMeshComponent, TransformComponent>();
        _terrainQuery = World.Query<RenderTerrainComponent, QuadtreeComponent, TerrainChunkComponent, TransformComponent>();

        World.System("VulkanRenderPass")
            .Kind<RenderPipeline>()
            .Run((Iter it) =>
            {
                if (!World.Has<RenderFrameContextComponent>()) return;

                ref var ctx = ref World.GetMut<RenderFrameContextComponent>();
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

                        var materialId = e.Has<MaterialComponent>() ? e.Get<MaterialComponent>().DescriptorSet : _material.DefaultMaterialDescriptorSet;
                        string pipelineId = "gbuffer"; // Default pipeline fallback

                        items.Add(new RenderBatchItem(e, pipelineId, meshId, materialId, items.Count));
                    });

                    //if (items.Count == 0) return;

                    // Sort items by Shader/Pipeline ID -> Material ID -> Mesh ID
                    items.Sort((a, b) =>
                    {
                        int shaderCompare = string.Compare(a.PipelineId, b.PipelineId, StringComparison.Ordinal);
                        if (shaderCompare != 0) return shaderCompare;

                        int materialCompare = a.MaterialId.Handle.CompareTo(b.MaterialId.Handle);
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
                        RenderArea = new Rect2D { Extent = _vulkan.PrimaryTarget.Swapchain.Extent },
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
                                nextItem.MaterialId.Handle != firstItem.MaterialId.Handle ||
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

                    // =========================================================================
                    // 3.5. PROCESS GPU-DISPLACED TERRAIN INSTANCES (Batched by MeshId)
                    // =========================================================================
                    _terrainQuery = World.Query<RenderTerrainComponent, QuadtreeComponent, TerrainChunkComponent, TransformComponent>();

                    List<TerrainBatchItem> terrainItems = new();

                    _terrainQuery.Each((Entity e, ref RenderTerrainComponent renderTag, ref QuadtreeComponent node, ref TerrainChunkComponent chunk, ref TransformComponent transform) =>
                    {
                        Entity planetEntity = node.PlanetEntity;
                        ref readonly var planetConfig = ref planetEntity.Get<PlanetComponent>();

                        if (_mesh.GetMesh(planetConfig.MeshId) == null) return;

                        terrainItems.Add(new TerrainBatchItem(node, planetEntity, planetConfig, transform, planetConfig.MeshId));
                    });

                    if (terrainItems.Count > 0)
                    {
                        // 1. Build a map of PlanetEntity -> Global Biome Buffer Offset
                        Dictionary<Entity, uint> planetBiomeOffsets = new();
                        uint currentGlobalBiomeIndex = 0;
                        Span<GpuBiomeData> globalBiomeSpan = _gbuffer.GlobalBiomeSsbo.GetMappedSpan<GpuBiomeData>();

                        foreach (var item in terrainItems)
                        {
                            if (planetBiomeOffsets.ContainsKey(item.PlanetEntity)) continue;

                            var biomeListProto = Proto.Index(item.PlanetConfig.BiomeList);
                            uint count = (uint)biomeListProto.Biomes.Count;

                            planetBiomeOffsets[item.PlanetEntity] = currentGlobalBiomeIndex;

                            for (int i = 0; i < count; i++)
                            {
                                var biomeProto = Proto.Index<BiomePrototype>(biomeListProto.Biomes[i].Id);
                                globalBiomeSpan[(int)(currentGlobalBiomeIndex + i)] = new GpuBiomeData
                                {
                                    Color = biomeProto.Color,
                                    Precipitation = biomeProto.Percipitation,
                                    Temperature = biomeProto.Temperature
                                };
                            }

                            currentGlobalBiomeIndex += count;
                        }

                        // Sort terrain items by MeshId to minimize bind state changes
                        terrainItems.Sort((a, b) => a.MeshId.CompareTo(b.MeshId));

                        var terrainPipeline = _pipeline.GetPipeline("terrain");
                        _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, terrainPipeline.Pipeline);

                        int terrainBatchStart = 0;
                        Span<TerrainInstanceData> mappedTerrainSsbo = _gbuffer.TerrainInstanceSsbo.GetMappedSpan<TerrainInstanceData>();
                        var terrainSpan = CollectionsMarshal.AsSpan(terrainItems);

                        while (terrainBatchStart < terrainItems.Count)
                        {
                            ref readonly var firstTerrainItem = ref terrainSpan[terrainBatchStart];
                            uint currentMeshId = firstTerrainItem.MeshId;
                            Entity currentPlanetEntity = firstTerrainItem.PlanetEntity;
                            PlanetComponent currentPlanetConfig = firstTerrainItem.PlanetConfig;

                            int terrainBatchSize = 0;

                            while (terrainBatchStart + terrainBatchSize < terrainSpan.Length && terrainBatchSize < MaxInstancesPerBatch)
                            {
                                ref readonly var nextItem = ref terrainSpan[terrainBatchStart + terrainBatchSize];

                                // Break if mesh changes, or if we cross into a different planet entity 
                                if (nextItem.MeshId != currentMeshId || nextItem.PlanetEntity != currentPlanetEntity)
                                    break;

                                var node = nextItem.Node;
                                var transform = nextItem.Transform;
                                var planetEntity = nextItem.PlanetEntity;
                                var planetConfig = nextItem.PlanetConfig;

                                var planetTransform = planetEntity.Has<TransformComponent>()
                                    ? (Vector3)planetEntity.Get<TransformComponent>().WorldMatrix.GetTranslation()
                                    : Vector3.Zero;

                                // Look up the precomputed biome offsets for this planet
                                uint bOffset = planetBiomeOffsets[planetEntity];
                                uint bCount = (uint)Proto.Index<BiomeListPrototype>(planetConfig.BiomeList.Id).Biomes.Count;

                                mappedTerrainSsbo[terrainBatchSize] = new TerrainInstanceData
                                {
                                    NodePosition = new Vector2D<float>((float)node.Position.X, (float)node.Position.Y),
                                    NodeSize = (float)node.Size,
                                    FaceIndex = (uint)node.Face,
                                    PlanetRadius = (float)node.PlanetRadius,
                                    MaxElevation = (float)planetConfig.MaxElevationInMeters,
                                    BiomeBufferOffset = bOffset, // Assigned per chunk instance
                                    BiomeCount = bCount,         // Assigned per chunk instance
                                    PlanetCenter = new Vector4(planetTransform, 0.0f)
                                };

                                terrainBatchSize++;
                            }

                            // =========================================================================
                            // 2. BIND VERTEX, INDEX BUFFERS, AND DESCRIPTOR SETS
                            // =========================================================================
                            VulkanMeshAsset sharedTerrainMesh = _mesh.GetMesh(currentMeshId)!;
                            Buffer vBuffer = sharedTerrainMesh.VertexBuffer;
                            ulong offset = 0;
                            _vulkan.Vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                            _vulkan.Vk.CmdBindIndexBuffer(cmd, sharedTerrainMesh.IndexBuffer, 0, IndexType.Uint32);

                            // Fetch descriptor set containing heightmap (binding 0) and Global Biome SSBO (binding 2)
                            DescriptorSet terrainDescriptorSet = currentPlanetEntity.Has<MaterialComponent>()
                                ? currentPlanetEntity.Get<MaterialComponent>().DescriptorSet
                                : _material.DefaultMaterialDescriptorSet;

                            _vulkan.Vk.CmdBindDescriptorSets(
                                cmd,
                                PipelineBindPoint.Graphics,
                                terrainPipeline.PipelineLayout,
                                firstSet: 0,
                                descriptorSetCount: 1,
                                pDescriptorSets: &terrainDescriptorSet,
                                dynamicOffsetCount: 0,
                                pDynamicOffsets: null
                            );

                            // =========================================================================
                            // 3. PUSH CONSTANTS & DRAW
                            // =========================================================================
                            Matrix4x4 viewProj = ctx.ViewProjectionMatrix;
                            _vulkan.Vk.CmdPushConstants(
                                cmd,
                                terrainPipeline.PipelineLayout,
                                ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                                0,
                                (uint)sizeof(Matrix4x4),
                                &viewProj
                            );

                            _vulkan.Vk.CmdDrawIndexed(
                                cmd,
                                indexCount: sharedTerrainMesh.IndexCount,
                                instanceCount: (uint)terrainBatchSize,
                                firstIndex: 0,
                                vertexOffset: 0,
                                firstInstance: 0
                            );

                            terrainBatchStart += terrainBatchSize;
                        }
                    }

                    _vulkan.Vk.CmdEndRendering(cmd);

                    // =========================================================================
                    // 4. PROCESS POST-PROCESS / LIGHTING PASSES
                    // =========================================================================
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT0.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT1.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT2.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.DepthTarget.Image, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, aspect);

                    var swapchain = _vulkan.PrimaryTarget.Swapchain;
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
                    VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr);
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
