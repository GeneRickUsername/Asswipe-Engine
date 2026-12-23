using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Components.Graphics;
using System.Numerics;
using System.Runtime.InteropServices;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics;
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

public sealed partial class VulkanRenderSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private VulkanMaterialManager _material = default!;
    [Dependency] private VulkanMeshManager _mesh = default!;
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private DeferredRenderPass _deferred = default!;
    [Dependency] private GBufferRenderPass _gbuffer = default!;
    [Dependency] private ShadowRenderPass _shadow = default!;
    [Dependency] private ParticleRenderPass _particles = default!;
    [Dependency] private PuddleRenderPass _puddles = default!;
    [Dependency] private BodyDamageTextures _bodyDamage = default!;
    [Dependency] private SurfaceLightingLut _lut = default!;
    [Dependency] private LightClusterGrid _clusters = default!;
    [Dependency] private RadianceCascadesPass _cascades = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private BloodFlowPass _bloodFlow = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;

    /// <summary>Exposure in EV: the lit scene is scaled by 2^EV before the tonemapper (applied in the lighting pass).</summary>
    public float ExposureEV { get; set; } = 0f;
    /// <summary>Gran Turismo tonemapper: max display brightness, contrast, linear start, linear length, black tightness, pedestal.</summary>
    public float TonemapMaxBrightness = 1f, TonemapContrast = 1f, TonemapLinearStart = 0.22f, TonemapLinearLength = 0.4f, TonemapBlack = 1.33f, TonemapPedestal = 0f;

    /// <summary>Ambient used outside the radiance cascade volume, and everywhere while the cascades are off.</summary>
    public Vector3 FallbackAmbient { get; set; } = new(0.05f, 0.05f, 0.05f);

    private const int MaxInstancesPerBatch = 512;

    private bool _boneOverflowWarned;
    private bool _instanceOverflowWarned;
    private bool _materialSlotOverflowWarned;

    // Arch: Define declarative QueryDescriptions instead of World.Query<...>()
    private readonly QueryDescription _renderQueryDesc = new QueryDescription()
        .WithAll<RenderMeshComponent, TransformComponent>();

    private readonly QueryDescription _terrainQueryDesc = new QueryDescription()
        .WithAll<RenderTerrainComponent, QuadtreeComponent, TerrainChunkComponent, TransformComponent>();

    // Route execution to the Render phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.Render;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // Access static render frame context
        CommandBuffer cmd = RenderFrameContext.CommandBuffer;

        unsafe
        {
            // =========================================================================
            // 1. UPDATE BONES & COLLECT / HIERARCHICALLY SORT BATCH ITEMS VIA QUERY
            // =========================================================================
            uint frameIndex = _vulkan.PrimaryTarget.Swapchain.CurrentFrame;
            int boneRegionBase = _gbuffer.BoneRegionBase(frameIndex);
            int instanceRegionBase = _gbuffer.InstanceRegionBase(frameIndex);
            int materialSlotRegionBase = _gbuffer.MaterialSlotRegionBase(frameIndex);
            int materialSlotsUsed = 0;
            Span<GpuMaterialSlot> mappedMaterialSlots = _gbuffer.MaterialSlotSsbo.GetMappedSpan<GpuMaterialSlot>();

            // Slot 0 of the region is the reserved identity (offset 0 = unskinned), so palettes start at 1.
            uint currentBoneMatrixOffset = 1;
            _gbuffer.GlobalBoneSsbo.GetMappedSpan<Matrix4x4>()[boneRegionBase] = Matrix4x4.Identity;

            List<RenderBatchItem> items = new();

            int slot = _spaces.SlotAt(RenderFrameContext.CameraPosition.ToDouble());
            Core.World.Query(in _renderQueryDesc, (Entity e, ref RenderMeshComponent meshComp, ref TransformComponent transform) =>
            {
                uint meshId = meshComp.MeshId;
                if (_mesh.GetMesh(meshId) == null) return;
                // Only the space the camera is in is drawn.
                if (_spaces.Map.Several && _spaces.SlotAt(transform.WorldMatrix.GetTranslation()) != slot) return;

                // Upload this frame's palette. Offsets are absolute indices into the bone SSBO (frame region base
                // included) so the shader can index globalBones[] directly.
                if (e.Has<SkinnedMeshComponent>())
                {
                    ref var skinned = ref e.Get<SkinnedMeshComponent>();
                    skinned.BoneMatrixOffset = 0;

                    Matrix4x4[]? palette = skinned.FinalBoneMatrices;
                    if (skinned.PaletteValid && palette != null && palette.Length > 0)
                    {
                        if (currentBoneMatrixOffset + (uint)palette.Length <= GBufferRenderPass.MaxBoneMatricesPerFrame)
                        {
                            palette.AsSpan().CopyTo(_gbuffer.GlobalBoneSsbo.GetMappedSpan<Matrix4x4>()
                                .Slice(boneRegionBase + (int)currentBoneMatrixOffset, palette.Length));
                            skinned.BoneMatrixOffset = (uint)boneRegionBase + currentBoneMatrixOffset;
                            currentBoneMatrixOffset += (uint)palette.Length;
                        }
                        else if (!_boneOverflowWarned)
                        {
                            _boneOverflowWarned = true;
                            LogWarning($"Bone SSBO full ({GBufferRenderPass.MaxBoneMatricesPerFrame} matrices per frame); extra skinned meshes draw in bind pose.");
                        }
                    }
                }

                var materialId = e.Has<MaterialComponent>() ? e.Get<MaterialComponent>().DescriptorSet : _material.DefaultMaterialDescriptorSet;
                string pipelineId = "gbuffer"; // Default pipeline fallback

                items.Add(new RenderBatchItem(e, pipelineId, meshId, materialId, items.Count));
            });

            // Sort items by Shader/Pipeline ID -> Mesh ID. Material ID used to sit between them, but materials are now
            // per-instance data, so sorting on it would only split a mesh's instances into separate draws.
            items.Sort((a, b) =>
            {
                int shaderCompare = string.Compare(a.PipelineId, b.PipelineId, StringComparison.Ordinal);
                if (shaderCompare != 0) return shaderCompare;

                // int materialCompare = a.MaterialId.Handle.CompareTo(b.MaterialId.Handle);
                // if (materialCompare != 0) return materialCompare;

                return a.MeshId.CompareTo(b.MeshId);
            });

            _lut.EnsureLoaded(); // material-ID lighting LUT, once the prototypes are in

            // Per-body damage textures painted since the last frame (copies, so outside any rendering pass).
            _bodyDamage.RecordUploads(cmd, frameIndex);
            // Blood running down the bodies (compute; the palettes above are this frame's).
            _bloodFlow.Record(cmd, frameIndex);

            // Clustered light culling (CPU binning for this camera) and radiance cascade ambient (compute, ray queries).
            // Both feed the lighting pass; the cascades must record outside a rendering pass, so they go here.
            uint clusterRegion = _clusters.Build(frameIndex);
            Vector4 camView = RenderFrameContext.DeferredLightingPushConstants.CameraView;
            bool cascadesOn = _cascades.Record(cmd, frameIndex, new Vector3(camView.X, camView.Y, camView.Z));
            _atmosphere.Record(cmd); // the sky's tables (SkySystem set this frame's view)
            ref DeferredLightingPushConstants lightingPush = ref RenderFrameContext.DeferredLightingPushConstants;
            lightingPush.CameraForward = new Vector4(RenderFrameContext.CameraForward, clusterRegion * LightClusterGrid.RegionUints);
            lightingPush.ClusterParams = new Vector4(_clusters.SliceParams, _cascades.Enabled && _cascades.FramesRecorded > 0 ? 1f : 0f,
                _ray.HasSceneThisFrame ? 1f : 0f); // w: the TLAS is safe to trace this frame (else no shadow rays)
            lightingPush.AmbientFallback = new Vector4(FallbackAmbient, MathF.Pow(2f, ExposureEV));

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
                ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(0.0f, 0) } // reversed Z: 0 = far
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
            DescriptorSet* descriptorSets = stackalloc DescriptorSet[3]; // hoisted: stackalloc inside the loop grows the stack per batch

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
                while (batchStart + batchSize < items.Count && batchSize < MaxInstancesPerBatch &&
                       RenderFrameContext.GlobalInstanceOffset + batchSize < GBufferRenderPass.MaxInstancesPerFrame)
                {
                    ref readonly var nextItem = ref itemSpan[batchStart + batchSize];
                    // Materials no longer split batches: surface materials travel per instance (material slot SSBO) and
                    // every batch binds the same descriptor sets, so all instances of a mesh draw in one call.
                    if (nextItem.PipelineId != firstItem.PipelineId ||
                        // nextItem.MaterialId.Handle != firstItem.MaterialId.Handle ||
                        nextItem.MeshId != firstItem.MeshId)
                        break;

                    Entity e = nextItem.Entity;
                    ref readonly var transform = ref e.Get<TransformComponent>();

                    uint boneOffset = 0;
                    if (e.Has<SkinnedMeshComponent>())
                        boneOffset = e.Get<SkinnedMeshComponent>().BoneMatrixOffset;

                    // Per-instance surface materials: copy this entity's slots into the frame's region of the slot SSBO.
                    uint slotOffset = 0, slotCount = 0;
                    if (e.Has<MaterialComponent>())
                    {
                        List<MaterialSlot>? slots = e.Get<MaterialComponent>().Slots;
                        if (slots is { Count: > 0 })
                        {
                            if (materialSlotsUsed + slots.Count <= GBufferRenderPass.MaxMaterialSlotsPerFrame)
                            {
                                slotOffset = (uint)(materialSlotRegionBase + materialSlotsUsed);
                                slotCount = (uint)slots.Count;
                                for (int s = 0; s < slots.Count; s++)
                                    mappedMaterialSlots[(int)slotOffset + s] = GpuMaterialSlot.From(slots[s], _lut.Defaults(slots[s].Type));
                                materialSlotsUsed += slots.Count;
                            }
                            else if (!_materialSlotOverflowWarned)
                            {
                                _materialSlotOverflowWarned = true;
                                LogWarning($"Material slot SSBO full ({GBufferRenderPass.MaxMaterialSlotsPerFrame} slots per frame); extra meshes draw without materials.");
                            }
                        }
                    }

                    mappedInstanceSsbo[instanceRegionBase + (int)(RenderFrameContext.GlobalInstanceOffset + batchSize)] = new InstanceData
                    {
                        WorldMatrix = transform.WorldMatrix.ToFloat(),
                        BoneBufferOffset = boneOffset,
                        MaterialSlotOffset = slotOffset,
                        MaterialSlotCount = slotCount,
                        // This body's layer in the damage texture array (0 = never hit: the shader skips it).
                        DamageLayer = _bodyDamage.LayerOf(e)
                    };
                    batchSize++;
                }

                if (batchSize == 0)
                {
                    if (!_instanceOverflowWarned)
                    {
                        _instanceOverflowWarned = true;
                        LogWarning($"Instance SSBO full ({GBufferRenderPass.MaxInstancesPerFrame} instances per frame); remaining meshes skipped.");
                    }
                    break;
                }

                Buffer vBuffer = mesh.VertexBuffer;
                ulong offset = 0;
                _vulkan.Vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                _vulkan.Vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);

                descriptorSets[0] = _material.DefaultMaterialDescriptorSet;
                descriptorSets[1] = _gbuffer.SkinningDescriptorSet;
                descriptorSets[2] = _material.SurfaceMaterialDescriptorSet; // material slots + detail/effect texture arrays

                _vulkan.Vk.CmdBindDescriptorSets(
                    cmd,
                    PipelineBindPoint.Graphics,
                    currentPipeline!.PipelineLayout,
                    firstSet: 0,
                    descriptorSetCount: 3,
                    pDescriptorSets: descriptorSets,
                    dynamicOffsetCount: 0,
                    pDynamicOffsets: null
                );

                Matrix4x4 viewProj = RenderFrameContext.ViewProjectionMatrix;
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
                    firstInstance: (uint)instanceRegionBase + RenderFrameContext.GlobalInstanceOffset
                );

                RenderFrameContext.GlobalInstanceOffset += (uint)batchSize;
                batchStart += batchSize;
            }

            // =========================================================================
            // 3.5. PROCESS GPU-DISPLACED TERRAIN INSTANCES
            // =========================================================================
            List<TerrainBatchItem> terrainItems = new();

            Core.World.Query(in _terrainQueryDesc, (Entity e, ref RenderTerrainComponent renderTag, ref QuadtreeComponent node, ref TerrainChunkComponent chunk, ref TransformComponent transform) =>
            {
                Entity planetEntity = node.PlanetEntity;
                if (_spaces.SlotOf(planetEntity) != slot) return;
                ref readonly var planetConfig = ref planetEntity.Get<PlanetComponent>();

                if (_mesh.GetMesh(planetConfig.MeshId) == null) return;

                terrainItems.Add(new TerrainBatchItem(node, planetEntity, planetConfig, transform, planetConfig.MeshId));
            });

            if (terrainItems.Count > 0)
            {
                Dictionary<Entity, uint> planetBiomeOffsets = new();
                uint currentGlobalBiomeIndex = 0;
                Span<GpuBiomeData> globalBiomeSpan = _gbuffer.GlobalBiomeSsbo.GetMappedSpan<GpuBiomeData>();

                foreach (var item in terrainItems)
                {
                    if (planetBiomeOffsets.ContainsKey(item.PlanetEntity)) continue;

                    uint count = (uint)item.PlanetConfig.BiomeList.Count;
                    planetBiomeOffsets[item.PlanetEntity] = currentGlobalBiomeIndex;

                    for (int i = 0; i < count; i++)
                    {
                        var biomeProto = Proto.Index(item.PlanetConfig.BiomeList[i]);
                        globalBiomeSpan[(int)(currentGlobalBiomeIndex + i)] = new GpuBiomeData
                        {
                            Color = biomeProto.Color,
                            Precipitation = biomeProto.Precipitation,
                            Temperature = biomeProto.Temperature,
                            GroundLayer = (uint)biomeProto.Ground,
                            ColorB = biomeProto.ColorB,
                            ColorC = biomeProto.ColorC
                        };
                    }

                    currentGlobalBiomeIndex += count;
                }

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

                        if (nextItem.MeshId != currentMeshId || nextItem.PlanetEntity != currentPlanetEntity)
                            break;

                        var node = nextItem.Node;
                        var planetEntity = nextItem.PlanetEntity;
                        var planetConfig = nextItem.PlanetConfig;

                        var planetTransform = planetEntity.Has<TransformComponent>()
                            ? (Vector3)planetEntity.Get<TransformComponent>().WorldMatrix.GetTranslation()
                            : Vector3.Zero;

                        uint bOffset = planetBiomeOffsets[planetEntity];
                        uint bCount = (uint)planetConfig.BiomeList.Count;

                        mappedTerrainSsbo[terrainBatchSize] = new TerrainInstanceData
                        {
                            NodePosition = new Vector2D<float>((float)node.Position.X, (float)node.Position.Y),
                            NodeSize = (float)node.Size,
                            FaceIndex = (uint)node.Face,
                            PlanetRadius = (float)node.PlanetRadius,
                            MaxElevation = (float)planetConfig.MaxElevationInMeters,
                            BiomeBufferOffset = bOffset,
                            BiomeCount = bCount,
                            PlanetCenter = new Vector4(planetTransform, planetConfig.WaterLevelRatio)
                        };

                        terrainBatchSize++;
                    }

                    VulkanMeshAsset sharedTerrainMesh = _mesh.GetMesh(currentMeshId)!;
                    Buffer vBuffer = sharedTerrainMesh.VertexBuffer;
                    ulong offset = 0;
                    _vulkan.Vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                    _vulkan.Vk.CmdBindIndexBuffer(cmd, sharedTerrainMesh.IndexBuffer, 0, IndexType.Uint32);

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

                    Matrix4x4 viewProj = RenderFrameContext.ViewProjectionMatrix;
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

            // =========================================================================
            // 3.75. PUDDLES and PARTICLES (rain / blood): blended into the g-buffer, depth-tested by the hardware
            // =========================================================================
            Vector4 cameraView = RenderFrameContext.DeferredLightingPushConstants.CameraView;
            // Puddles on the ground first, so drops in flight and fresh stains draw over them.
            _puddles.Record(cmd, frameIndex, RenderFrameContext.ViewProjectionMatrix, new Vector3(cameraView.X, cameraView.Y, cameraView.Z));
            _particles.Record(cmd, frameIndex, RenderFrameContext.ViewProjectionMatrix, new Vector3(cameraView.X, cameraView.Y, cameraView.Z));

            _vulkan.Vk.CmdEndRendering(cmd);

            // =========================================================================
            // 4. PROCESS POST-PROCESS / LIGHTING PASSES
            // =========================================================================
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT0.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT1.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.GBufferRT2.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.DepthTarget.Image, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, aspect);

            var swapchain = _vulkan.PrimaryTarget.Swapchain;
            // Lighting goes to the HDR target; the tonemapper resolves it to the swapchain below.
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.HdrTarget.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);

            RenderingAttachmentInfo lightingAttachment = CreateAttachmentInfo(
                _deferred.HdrTarget.ImageView,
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

            fixed (DeferredLightingPushConstants* pushData = &RenderFrameContext.DeferredLightingPushConstants)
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

            // =========================================================================
            // 5. TONEMAP: HDR -> swapchain (Gran Turismo curve)
            // =========================================================================
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _deferred.HdrTarget.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
            RenderingAttachmentInfo swapAttachment = CreateAttachmentInfo(swapchain.SwapchainImageViews[swapchain.ImageIndex], ImageLayout.ColorAttachmentOptimal,
                new ClearValue { Color = new ClearColorValue(0f, 0f, 0f, 1f) });
            RenderingInfo tonemapInfo = new()
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D { Extent = swapchain.Extent },
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &swapAttachment
            };
            _vulkan.Vk.CmdBeginRendering(cmd, &tonemapInfo);
            var tonemap = _pipeline.GetPipeline("tonemap");
            _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, tonemap.Pipeline);
            DescriptorSet tonemapSet = _deferred.TonemapSet;
            _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, tonemap.PipelineLayout, 0, 1, &tonemapSet, 0, null);
            Vector4* tonemapPush = stackalloc Vector4[2];
            tonemapPush[0] = new Vector4(TonemapMaxBrightness, TonemapContrast, TonemapLinearStart, TonemapLinearLength);
            tonemapPush[1] = new Vector4(TonemapBlack, TonemapPedestal, IsSrgb(swapchain.ImageFormat) ? 0f : 1f, 0f);
            _vulkan.Vk.CmdPushConstants(cmd, tonemap.PipelineLayout, ShaderStageFlags.FragmentBit, 0, 32, tonemapPush);
            _vulkan.Vk.CmdDraw(cmd, 3, 1, 0, 0);
            _vulkan.Vk.CmdEndRendering(cmd);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr);
        }
    }

    private static bool IsSrgb(Format f) => f.ToString().EndsWith("Srgb", StringComparison.Ordinal);

    private static RenderingAttachmentInfo CreateAttachmentInfo(ImageView view, ImageLayout layout, ClearValue clear)
        => new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clear };
}


