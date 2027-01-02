using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Components.Graphics;
using System.Numerics;
using System.Runtime.InteropServices;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Ground;
using Asswipe.Client.Systems.Ocean;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Graphics.Ocean;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Graphics;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Systems.Vulkan;

public sealed partial class VulkanRenderSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private SceneGeometrySystem _geometry = default!;
    [Dependency] private OceanDrawSystem _ocean = default!;
    [Dependency] private WormholePass _wormhole = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private DeferredRenderPass _deferred = default!;
    [Dependency] private GBufferRenderPass _gbuffer = default!;
    [Dependency] private ShadowRenderPass _shadow = default!;
    [Dependency] private SpringRenderPass _springs = default!;
    [Dependency] private ParticleRenderPass _particles = default!;
    [Dependency] private PuddleRenderPass _puddles = default!;
    [Dependency] private FoliageRenderPass _foliage = default!;
    [Dependency] private SurfaceInteractionPass _interaction = default!;
    [Dependency] private LocalFluidPass _localFluid = default!;
    [Dependency] private GrassPass _grass = default!;
    [Dependency] private BodyDamageTextures _bodyDamage = default!;
    [Dependency] private LightClusterGrid _clusters = default!;
    [Dependency] private BounceLightPass _bounceLight = default!;
    [Dependency] private BounceLightSystem _bounce = default!;
    [Dependency] private GraphicsSettingsSystem _settings = default!;
    [Dependency] private GpuTimers _timers = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private BloodFlowPass _bloodFlow = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    [Dependency] private EffectViewBuffer _effectView = default!;
    [Dependency] private ReflectionPass _reflections = default!;
    [Dependency] private GlassPass _glass = default!;
    [Dependency] private SeaThroughPass _seaThrough = default!;
    [Dependency] private WidgetRenderSystem _widgets = default!;
    [Dependency] private PictureEffectsPass _pictureEffects = default!;

    private static readonly PictureEffectsPrototype DefaultEffects = new();
    private readonly List<(int Slot, Vector3D<double> Eye)> _eyes = [];
    private float _seconds;
    public double GatherMs, SurfaceMs, OceanMs;

    /// <summary>Exposure in EV: the lit scene is scaled by 2^EV before the tonemapper (applied in the lighting pass).</summary>
    public float ExposureEV { get; set; } = 0f;
    /// <summary>Gran Turismo tonemapper: max display brightness, contrast, linear start, linear length, black tightness, pedestal.</summary>
    public float TonemapMaxBrightness = 1f, TonemapContrast = 1f, TonemapLinearStart = 0.22f, TonemapLinearLength = 0.4f, TonemapBlack = 1.33f, TonemapPedestal = 0f;

    /// <summary>Ambient where no bounced light is known yet.</summary>
    public Vector3 FallbackAmbient { get; set; } = new(0.05f, 0.05f, 0.05f);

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
            // 1. UPLOAD WHAT IS TO BE DRAWN
            // =========================================================================
            uint frameIndex = _vulkan.PrimaryTarget.Swapchain.CurrentFrame;
            int slot = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(RenderFrameContext.Eye); // only the space the camera is in is drawn
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            _geometry.Begin(frameIndex);
            _eyes.Clear();
            _eyes.Add((slot, RenderFrameContext.Eye));
            // Only gather G-buffer batches for the camera space: wormholes now trace the unified hardware TLAS directly (zero cubemaps!).
            _geometry.Gather(slot, RenderFrameContext.Eye);

            GatherMs = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            start = System.Diagnostics.Stopwatch.GetTimestamp();
            // Per-body damage textures painted since the last frame (copies, so outside any rendering pass).
            _bodyDamage.RecordUploads(cmd, frameIndex);
            // Blood running down the bodies (compute; the palettes above are this frame's).
            _bloodFlow.Record(cmd, frameIndex);
            // CubeSphere Spatial-Hash SurfaceInteractionField -> Local 2D Sea & Wind Sims -> GPU Compute Grass culling/compaction
            if (!RenderFrameContext.MapEditorView)
            {
                _interaction.Record(cmd, frameIndex);
                _localFluid.Record(cmd, frameIndex);
            }
            _grass.RecordCompute(cmd, frameIndex);
            _foliage.RecordCompute(cmd, frameIndex, RenderFrameContext.Eye, RenderFrameContext.MapEditorView);
            _timers.Mark(cmd, "Interaction + fluid + grass");

            // Clustered light culling (CPU binning for this camera) and the bounced light (compute, ray queries).
            // Both feed the lighting pass; that must record outside a rendering pass, so they go here.
            uint clusterRegion = _clusters.Build(frameIndex);
            Vector4 camView = RenderFrameContext.DeferredLightingPushConstants.CameraView;
            var eye = new Vector3(camView.X, camView.Y, camView.Z);
            _timers.Mark(cmd, "Blood and wounds");
            SurfaceMs = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            start = System.Diagnostics.Stopwatch.GetTimestamp();
            _ocean.Record(cmd, frameIndex, _eyes);
            OceanMs = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _timers.Mark(cmd, "Waves");
            _bounceLight.Effort = RenderFrameContext.MapEditorView
                ? MathF.Min(_settings.Current.BounceLightEffort, 0.25f)
                : _settings.Current.BounceLightEffort;
            _bounceLight.Limit(_settings.Current.LightBounces, _settings.Current.GlassPasses);
            _bounceLight.Record(cmd, frameIndex, eye, deltaTime, _bounce.Sky, _bounce.OpenSky);
            _timers.Mark(cmd, "Bounced light");
            var effects = Proto.TryIndex<PictureEffectsPrototype>(PictureEffectsPrototype.DefaultId) ?? DefaultEffects;
            _atmosphere.SunGlow = effects.SunGlow;
            _atmosphere.Record(cmd); // the sky's tables (SkySystem set this frame's view)
            ref DeferredLightingPushConstants lightingPush = ref RenderFrameContext.DeferredLightingPushConstants;
            _timers.Mark(cmd, "Sky");
            lightingPush.CameraView.W = _settings.Current.ShadowedLamps;
            lightingPush.CameraForward = new Vector4(RenderFrameContext.CameraForward, clusterRegion * LightClusterGrid.RegionUints);
            lightingPush.ClusterParams = new Vector4(_clusters.SliceParams, _bounceLight.Enabled ? 1f : 0f,
                _ray.HasSceneThisFrame ? 1f + (_ray.HasGlassInTlas ? _settings.Current.GlassPasses : 0) : 0f); // w: 0 = no TLAS, 1 = pure opaque RT fast-path, 1+N = glass passes
            lightingPush.AmbientFallback = new Vector4(FallbackAmbient, MathF.Pow(2f, ExposureEV));

            _wormhole.GlassPasses = _settings.Current.GlassPasses;
            _wormhole.Record(cmd, frameIndex, _ray.HasSceneThisFrame, lightingPush.AmbientFallback.W);
            _timers.Mark(cmd, "Wormhole view");

            // =========================================================================
            // 2. BEGIN G-BUFFER RENDERING PASS
            // =========================================================================
            Format depthFormat = _deferred.DepthTarget.Format;
            ImageAspectFlags aspect = FoxPipelineFactory.GetDepthAspectFlags(depthFormat);

            // Batch all 4 G-buffer transitions into ONE pipeline barrier (saves 3 driver flushes/frame!)
            ImageMemoryBarrier* gbufIn = stackalloc ImageMemoryBarrier[4];
            var colorRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            const AccessFlags gbufInSrcAccess = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit;
            gbufIn[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.ColorAttachmentOptimal, SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored, Image = _deferred.GBufferRT0.Image, SubresourceRange = colorRange, SrcAccessMask = gbufInSrcAccess, DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit };
            gbufIn[1] = gbufIn[0] with { Image = _deferred.GBufferRT1.Image };
            gbufIn[2] = gbufIn[0] with { Image = _deferred.GBufferRT2.Image };
            gbufIn[3] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.DepthStencilAttachmentOptimal, SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored, Image = _deferred.DepthTarget.Image, SubresourceRange = new ImageSubresourceRange(aspect, 0, 1, 0, 1), SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit | AccessFlags.TransferReadBit, DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit };
            _vulkan.Vk.CmdPipelineBarrier(cmd,
                PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit | PipelineStageFlags.TransferBit,
                PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit,
                0, 0, null, 0, null, 4, gbufIn);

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
            // 3. SOLID THINGS, PLANET GROUND, AND GPU-INSTANCED FOLIAGE / IMPOSTORS
            // =========================================================================
            _geometry.Draw(cmd, slot, RenderFrameContext.Eye, RenderFrameContext.ViewFromEye);
            _timers.Mark(cmd, "Solid + terrain");
            var fromEye = RenderFrameContext.ViewFromEye.ToFloat();
            _foliage.Record(cmd, frameIndex, fromEye, _seconds);
            _timers.Mark(cmd, "Foliage + impostors");
            _grass.Draw(cmd, frameIndex, fromEye, _seconds);
            _timers.Mark(cmd, "Grass blades (indirect)");
            bool seaClear = _ocean.ClearInSight && _seaThrough.Ready;
            if (seaClear)
            {
                _vulkan.Vk.CmdEndRendering(cmd);
                _seaThrough.Keep(cmd);
                for (int i = 0; i < 3; i++) attachments[i].LoadOp = AttachmentLoadOp.Load;
                depthAttachment.LoadOp = AttachmentLoadOp.Load;
                _vulkan.Vk.CmdBeginRendering(cmd, &gbufferPassInfo);
            }
            _ocean.Draw(cmd, slot, RenderFrameContext.Eye, RenderFrameContext.ViewFromEye, true, seaClear);

            // =========================================================================
            // 3.75. PUDDLES and PARTICLES (rain / blood): blended into the g-buffer, depth-tested by the hardware
            // =========================================================================
            // Puddles on the ground first, so drops in flight and fresh stains draw over them.
            _springs.Record(cmd, frameIndex, fromEye, RenderFrameContext.Eye);
            _puddles.Record(cmd, frameIndex, fromEye, RenderFrameContext.Eye);
            _particles.Record(cmd, frameIndex, fromEye, RenderFrameContext.Eye);

            _vulkan.Vk.CmdEndRendering(cmd);
            _timers.Mark(cmd, "Drawing");

            // =========================================================================
            // 4. PROCESS POST-PROCESS / LIGHTING PASSES
            // =========================================================================
            // Batch all 4 G-buffer -> ShaderRead + HDR -> ColorAttachment transitions into ONE pipeline barrier!
            ImageMemoryBarrier* gbufOut = stackalloc ImageMemoryBarrier[5];
            gbufOut[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.ColorAttachmentOptimal, NewLayout = ImageLayout.ShaderReadOnlyOptimal, SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored, Image = _deferred.GBufferRT0.Image, SubresourceRange = colorRange, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            gbufOut[1] = gbufOut[0] with { Image = _deferred.GBufferRT1.Image };
            gbufOut[2] = gbufOut[0] with { Image = _deferred.GBufferRT2.Image };
            gbufOut[3] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.DepthStencilAttachmentOptimal, NewLayout = ImageLayout.ShaderReadOnlyOptimal, SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored, Image = _deferred.DepthTarget.Image, SubresourceRange = new ImageSubresourceRange(aspect, 0, 1, 0, 1), SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            gbufOut[4] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.ColorAttachmentOptimal, SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored, Image = _deferred.HdrTarget.Image, SubresourceRange = colorRange, SrcAccessMask = gbufInSrcAccess, DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit };
            _vulkan.Vk.CmdPipelineBarrier(cmd,
                PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit | PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit,
                PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.ColorAttachmentOutputBit,
                0, 0, null, 0, null, 5, gbufOut);

            var swapchain = _vulkan.PrimaryTarget.Swapchain;
            _foliage.BuildHiZ(cmd, _deferred, RenderFrameContext.Eye, fromEye, RenderFrameContext.MapEditorView);
            _bounceLight.Mark(cmd, frameIndex, lightingPush.InvViewProj, eye, swapchain.Extent);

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
            _timers.Mark(cmd, "Lights and shadows");

            // =========================================================================
            // 5. REFLECTIONS AND THE GLOW OF AIR, added to the lit scene
            // =========================================================================
            var settings = _settings.Current;
            _deferred.HdrTarget.Move(cmd, ImageLayout.ColorAttachmentOptimal, ImageLayout.General);
            _effectView.Send(cmd, ViewOf(effects, settings, lightingPush));
            _reflections.Record(cmd, frameIndex, settings.Reflections, settings.LampHalos && _ray.HasSceneThisFrame);
            _timers.Mark(cmd, "Reflections");
            if (seaClear) _seaThrough.Record(cmd, frameIndex);
            _timers.Mark(cmd, "Under water");
            _widgets.DrawInScene(cmd); // screens, which may be behind glass
            _timers.Mark(cmd, "Screens");
            if (_geometry.HasGlass(slot)) _glass.Record(cmd, frameIndex, () => _geometry.DrawGlass(cmd, slot, RenderFrameContext.Eye, RenderFrameContext.ViewFromEye));
            _timers.Mark(cmd, "Glass");
            _deferred.HdrTarget.Move(cmd, ImageLayout.General, ImageLayout.ColorAttachmentOptimal);

            // Pass 2 of Scheuermann's TAA-Free Dual-Pass Hair Rendering: forward alpha-blended wispy hair strands + Marschner Kajiya-Kay sheen
            if (_geometry.HasHairCards(slot))
            {
                var depthToReadOnly = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.ShaderReadOnlyOptimal,
                    NewLayout = ImageLayout.DepthStencilReadOnlyOptimal,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Image = _deferred.DepthTarget.Image,
                    SubresourceRange = new ImageSubresourceRange(aspect, 0, 1, 0, 1),
                    SrcAccessMask = AccessFlags.ShaderReadBit,
                    DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit
                };
                _vulkan.Vk.CmdPipelineBarrier(cmd,
                    PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit,
                    PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit,
                    0, 0, null, 0, null, 1, &depthToReadOnly);

                RenderingAttachmentInfo hairColorAtt = new()
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = _deferred.HdrTarget.ImageView,
                    ImageLayout = ImageLayout.ColorAttachmentOptimal,
                    LoadOp = AttachmentLoadOp.Load,
                    StoreOp = AttachmentStoreOp.Store
                };
                RenderingAttachmentInfo hairDepthAtt = new()
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = _deferred.DepthTarget.ImageView,
                    ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal,
                    LoadOp = AttachmentLoadOp.Load,
                    StoreOp = AttachmentStoreOp.DontCare
                };
                RenderingInfo hairPassInfo = new()
                {
                    SType = StructureType.RenderingInfo,
                    RenderArea = new Rect2D { Extent = swapchain.Extent },
                    LayerCount = 1,
                    ColorAttachmentCount = 1,
                    PColorAttachments = &hairColorAtt,
                    PDepthAttachment = &hairDepthAtt
                };
                _vulkan.Vk.CmdBeginRendering(cmd, &hairPassInfo);
                _geometry.DrawHairCardsForward(cmd, slot, RenderFrameContext.Eye, RenderFrameContext.ViewFromEye, _deferred.DescriptorSet, new Vector4(eye, lightingPush.AmbientFallback.W));
                _vulkan.Vk.CmdEndRendering(cmd);

                var depthBackToSampled = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.DepthStencilReadOnlyOptimal,
                    NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Image = _deferred.DepthTarget.Image,
                    SubresourceRange = new ImageSubresourceRange(aspect, 0, 1, 0, 1),
                    SrcAccessMask = AccessFlags.DepthStencilAttachmentReadBit,
                    DstAccessMask = AccessFlags.ShaderReadBit
                };
                _vulkan.Vk.CmdPipelineBarrier(cmd,
                    PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit,
                    PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit,
                    0, 0, null, 0, null, 1, &depthBackToSampled);
            }

            _wormhole.Show(cmd, frameIndex);
            _timers.Mark(cmd, "Wormhole 4D RT");

            // =========================================================================
            // 6. THE LENS AND THE SCREEN: depth of field, hot air, bloom, flares, tone curve, smooth edges
            // =========================================================================
            _deferred.HdrTarget.Move(cmd, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
            _pictureEffects.Record(cmd, effects, settings,
                (new Vector4(TonemapMaxBrightness, TonemapContrast, TonemapLinearStart, TonemapLinearLength), new Vector4(TonemapBlack, TonemapPedestal, 0f, 0f)));
            _seconds = (_seconds + deltaTime) % 3600f;
            _timers.Mark(cmd, "Lens and tones");
        }
    }

    private EffectView ViewOf(PictureEffectsPrototype effects, GraphicsSettings settings, in DeferredLightingPushConstants lighting) => new()
    {
        InvViewProj = lighting.InvViewProj, ViewProj = RenderFrameContext.ViewFromEye.ToFloat(),
        Camera = new Vector4(lighting.CameraView.X, lighting.CameraView.Y, lighting.CameraView.Z, lighting.AmbientFallback.W),
        Forward = new Vector4(RenderFrameContext.CameraForward, _vulkan.PrimaryTarget.Swapchain.Extent.Height * 0.5f / MathF.Tan(RenderFrameContext.CameraFovY * 0.5f)),
        Ambient = new Vector4(FallbackAmbient, _ray.HasSceneThisFrame ? 1f : 0f),
        Sun = new Vector4(_bounce.Sky.SunShare, _bounceLight.Enabled ? 1f : 0f),
        Reflect = new Vector4(effects.MirrorRoughness, effects.MirrorReach, settings.Reflections ? effects.MirrorStrength : 0f, settings.TracedReflections ? 1f : 0f),
        Halo = new Vector4(effects.Halo, _seconds, settings.GlassPasses, 0f),
        Focus = _pictureEffects.Focus,
        Water = _pictureEffects.Water
    };

    private static RenderingAttachmentInfo CreateAttachmentInfo(ImageView view, ImageLayout layout, ClearValue clear)
        => new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clear };
}
