using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Performant GPU 2D Local Sea (Shallow-Water Wave/Wake/Foam/Wet-Sand Hysteresis) and Local Wind
/// (Semi-Lagrangian Advected Wind/Terrain Deflection/Gust/Vortex) simulation pass.
/// <para>Uses two 128×128 RGBA16F ping-pong pairs (~512 KB total VRAM) running two tiny 8×8-WG substeps
/// per frame (Ping -&gt; Pong -&gt; Ping, ~0.07 ms GPU total) so <see cref="SeaTexture"/> and <see cref="WindTexture"/>
/// remain permanently bound in <c>ShaderReadOnlyOptimal</c> with zero descriptor churn.</para>
/// </summary>
public sealed class LocalFluidPass : EngineClass, IDisposable
{
    public const int GridSize = 128;
    public const float SeaSpanMeters = 64f;    // 0.50 m/texel around camera
    public const float WindSpanMeters = 160f;  // 1.25 m/texel around camera
    public const int MaxImpulses = 64;

    public const string SeaTextureResource = "LocalSeaFluidTex";
    public const string WindTextureResource = "LocalWindFluidTex";
    public const string ParamsBufferResource = "LocalFluidParamsUBO";

    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanTextureManager _textures = default!;

    [StructLayout(LayoutKind.Sequential)]
    public struct GpuFluidImpulse
    {
        public Vector4 PosRadius; // xy = tangent offset from grid anchor (m), z = radius (m), w = height above sea (m)
        public Vector4 VelMeta;   // xy = tangent velocity (m/s), z = vertical speed (m/s), w = strength (>0 water+wind, <0 wind-only)
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct LocalFluidParamsUbo
    {
        public Vector4 SeaAnchorAndSize;   // xyz = anchor planet-local, w = SeaSpanMeters
        public Vector4 WindAnchorAndSize;  // xyz = anchor planet-local, w = WindSpanMeters
        public Vector4 TanU;               // xyz = planet-local +U unit tangent, w = seaLevelMeters
        public Vector4 TanV;               // xyz = planet-local +V unit tangent, w = timeSeconds
        public Vector4 UpAndActive;        // xyz = planet-local unit up, w = activeFlag (1 = on planet)
        public Vector4 BaseWind;           // xy = prevailing wind (u, v) m/s, z = windSpeed, w = dt
        public Vector4 ScrollAndSubstep;   // xy = sea texel scroll, zw = wind texel scroll
        public Vector4 PlanetInfo;         // x = planetRadius, y = relief, z = seaLevelRatio, w = impulseCount
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SimPush
    {
        public uint Substep;
        public float SubDt;
        public float ClearFlag;
        public uint ImpulseCount;
    }

    public VulkanTextureAsset SeaTexture { get; private set; } = null!;
    public VulkanTextureAsset WindTexture { get; private set; } = null!;
    public VulkanBuffer ParamsUbo { get; private set; } = null!;

    private VulkanTextureAsset _seaPong = null!;
    private VulkanTextureAsset _windPong = null!;
    private VulkanTextureAsset _seaTerrainTex = null!;
    private VulkanTextureAsset _windTerrainTex = null!;
    private VulkanBuffer _seaTerrainStaging = null!;
    private VulkanBuffer _windTerrainStaging = null!;
    private VulkanBuffer _seaImpulseSsbo = null!;
    private VulkanBuffer _windImpulseSsbo = null!;

    private ComputeProgram _seaCompute = null!;
    private ComputeProgram _windCompute = null!;

    private uint _framesInFlight = 2;
    private bool _initializedImages;
    private bool _pendingClear = true;
    private bool _seaTerrainDirty;
    private bool _windTerrainDirty;
    private Vector2[]? _pendingSeaTerrain;
    private Vector2[]? _pendingWindTerrain;

    private LocalFluidParamsUbo _stagedParams;
    private readonly List<GpuFluidImpulse> _stagedSeaImpulses = new(MaxImpulses);
    private readonly List<GpuFluidImpulse> _stagedWindImpulses = new(MaxImpulses);
    private float _stagedDt = 1f / 60f;
    private bool _stagedSeaActive;

    public unsafe void Initialize(uint framesInFlight = 2)
    {
        _framesInFlight = Math.Max(1u, framesInFlight);

        SeaTexture  = _textures.CreateStorageTexture(GridSize, GridSize, Format.R16G16B16A16Sfloat, Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);
        _seaPong    = _textures.CreateStorageTexture(GridSize, GridSize, Format.R16G16B16A16Sfloat, Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);
        WindTexture = _textures.CreateStorageTexture(GridSize, GridSize, Format.R16G16B16A16Sfloat, Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);
        _windPong   = _textures.CreateStorageTexture(GridSize, GridSize, Format.R16G16B16A16Sfloat, Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);

        _seaTerrainTex  = _textures.CreateStorageTexture(GridSize, GridSize, Format.R32G32Sfloat, Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);
        _windTerrainTex = _textures.CreateStorageTexture(GridSize, GridSize, Format.R32G32Sfloat, Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);

        _textures.RegisterTexture(SeaTextureResource, SeaTexture);
        _textures.RegisterTexture(WindTextureResource, WindTexture);

        ulong terrBytes = (ulong)(GridSize * GridSize * Marshal.SizeOf<Vector2>());
        _seaTerrainStaging  = _buffer.CreateBuffer(terrBytes, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _windTerrainStaging = _buffer.CreateBuffer(terrBytes, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        ulong uboBytes = (ulong)Marshal.SizeOf<LocalFluidParamsUbo>();
        ParamsUbo = _buffer.CreateBuffer(uboBytes, BufferUsageFlags.UniformBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        ParamsUbo.GetMappedSpan<LocalFluidParamsUbo>()[0] = new LocalFluidParamsUbo
        {
            SeaAnchorAndSize = new Vector4(0f, 0f, 0f, SeaSpanMeters),
            WindAnchorAndSize = new Vector4(0f, 0f, 0f, WindSpanMeters)
        };

        ulong impSliceBytes = (ulong)(MaxImpulses * Marshal.SizeOf<GpuFluidImpulse>());
        _seaImpulseSsbo  = _buffer.CreateBuffer(_framesInFlight * impSliceBytes, BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _windImpulseSsbo = _buffer.CreateBuffer(_framesInFlight * impSliceBytes, BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        // 2 descriptor sets per frame-in-flight: (f*2 + 0) = Ping->Pong, (f*2 + 1) = Pong->Ping
        _seaCompute = new ComputeProgram(_vulkan, sets: _framesInFlight * 2u, pushSize: (uint)Marshal.SizeOf<SimPush>(),
            DescriptorType.CombinedImageSampler, // 0: u_PrevState
            DescriptorType.StorageImage,         // 1: u_NextState
            DescriptorType.CombinedImageSampler, // 2: u_TerrainHeight
            DescriptorType.StorageBuffer,        // 3: ImpulseBuffer
            DescriptorType.UniformBuffer);       // 4: LocalFluidParams

        _windCompute = new ComputeProgram(_vulkan, sets: _framesInFlight * 2u, pushSize: (uint)Marshal.SizeOf<SimPush>(),
            DescriptorType.CombinedImageSampler, // 0: u_PrevWind
            DescriptorType.StorageImage,         // 1: u_NextWind
            DescriptorType.CombinedImageSampler, // 2: u_TerrainHeight
            DescriptorType.StorageBuffer,        // 3: ImpulseBuffer
            DescriptorType.UniformBuffer);       // 4: LocalFluidParams

        var vk = _vulkan.Vk;
        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[5];
        for (uint f = 0; f < _framesInFlight; f++)
        {
            for (uint step = 0; step < 2; step++)
            {
                uint idx = f * 2u + step;
                // Sea
                var sPrev = step == 0 ? SeaTexture : _seaPong;
                var sNext = step == 0 ? _seaPong : SeaTexture;
                DescriptorImageInfo spInfo = new() { Sampler = sPrev.Sampler, ImageView = sPrev.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorImageInfo snInfo = new() { ImageView = sNext.ImageView, ImageLayout = ImageLayout.General };
                DescriptorImageInfo stInfo = new() { Sampler = _seaTerrainTex.Sampler, ImageView = _seaTerrainTex.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorBufferInfo siInfo = new() { Buffer = _seaImpulseSsbo.Handle, Offset = f * impSliceBytes, Range = impSliceBytes };
                DescriptorBufferInfo suInfo = new() { Buffer = ParamsUbo.Handle, Offset = 0, Range = uboBytes };
                writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _seaCompute.Sets[idx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &spInfo };
                writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _seaCompute.Sets[idx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &snInfo };
                writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _seaCompute.Sets[idx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &stInfo };
                writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _seaCompute.Sets[idx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &siInfo };
                writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _seaCompute.Sets[idx], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &suInfo };
                vk.UpdateDescriptorSets(_vulkan.Device, 5, writes, 0, null);

                // Wind
                var wPrev = step == 0 ? WindTexture : _windPong;
                var wNext = step == 0 ? _windPong : WindTexture;
                DescriptorImageInfo wpInfo = new() { Sampler = wPrev.Sampler, ImageView = wPrev.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorImageInfo wnInfo = new() { ImageView = wNext.ImageView, ImageLayout = ImageLayout.General };
                DescriptorImageInfo wtInfo = new() { Sampler = _windTerrainTex.Sampler, ImageView = _windTerrainTex.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorBufferInfo wiInfo = new() { Buffer = _windImpulseSsbo.Handle, Offset = f * impSliceBytes, Range = impSliceBytes };
                writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _windCompute.Sets[idx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &wpInfo };
                writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _windCompute.Sets[idx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &wnInfo };
                writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _windCompute.Sets[idx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &wtInfo };
                writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _windCompute.Sets[idx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &wiInfo };
                writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _windCompute.Sets[idx], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &suInfo };
                vk.UpdateDescriptorSets(_vulkan.Device, 5, writes, 0, null);
            }
        }
    }

    public void QueueTerrainUpload(Vector2[] seaTerrain, Vector2[] windTerrain, bool clearFluid)
    {
        _pendingSeaTerrain = seaTerrain;
        _pendingWindTerrain = windTerrain;
        _seaTerrainDirty = true;
        _windTerrainDirty = true;
        if (clearFluid) _pendingClear = true;
    }

    public void StageFrame(
        in LocalFluidParamsUbo ubo,
        ReadOnlySpan<GpuFluidImpulse> seaImpulses,
        ReadOnlySpan<GpuFluidImpulse> windImpulses,
        float deltaTime,
        bool requestClear = false,
        bool seaActive = false)
    {
        _stagedParams = ubo;
        _stagedDt = Math.Clamp(deltaTime, 0.002f, 0.033f);
        _stagedSeaActive = seaActive;
        if (requestClear) _pendingClear = true;

        _stagedSeaImpulses.Clear();
        int sc = Math.Min(seaImpulses.Length, MaxImpulses);
        for (int i = 0; i < sc; i++) _stagedSeaImpulses.Add(seaImpulses[i]);

        _stagedWindImpulses.Clear();
        int wc = Math.Min(windImpulses.Length, MaxImpulses);
        for (int i = 0; i < wc; i++) _stagedWindImpulses.Add(windImpulses[i]);
    }

    /// <summary>Runs the local sea + local wind GPU compute simulations outside any rendering pass (~0.07 ms GPU).</summary>
    public unsafe void Record(CommandBuffer cmd, uint frameIndex, bool allowTerrainUpload = true)
    {
        var vk = _vulkan.Vk;
        if (!_initializedImages)
        {
            _initializedImages = true;
            ClearColorValue zero = new(0f, 0f, 0f, 0f);
            ImageSubresourceRange range = new(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            ReadOnlySpan<Image> imgs = [SeaTexture.Image, _seaPong.Image, WindTexture.Image, _windPong.Image, _seaTerrainTex.Image, _windTerrainTex.Image];
            foreach (var img in imgs)
            {
                VulkanBarrierHelper.TransitionImageLayout(vk, cmd, img, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
                vk.CmdClearColorImage(cmd, img, ImageLayout.TransferDstOptimal, &zero, 1, &range);
                VulkanBarrierHelper.TransitionImageLayout(vk, cmd, img, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            }
        }

        // Skip all fluid compute when off-planet / high altitude (UpAndActive.W == 0)
        if (_stagedParams.UpAndActive.W < 0.5f) return;

        bool runSea = _stagedSeaActive || _pendingClear || _stagedSeaImpulses.Count > 0;

        // Upload terrain height/slope snapshots when anchor shifts (skip on compute-bypass submits so staging never races with in-flight graphics!)
        if (allowTerrainUpload && runSea && _seaTerrainDirty && _pendingSeaTerrain != null)
        {
            _seaTerrainDirty = false;
            _pendingSeaTerrain.AsSpan().CopyTo(_seaTerrainStaging.GetMappedSpan<Vector2>());
            UploadGrid(cmd, _seaTerrainStaging.Handle, _seaTerrainTex.Image);
        }
        if (allowTerrainUpload && _windTerrainDirty && _pendingWindTerrain != null)
        {
            _windTerrainDirty = false;
            _pendingWindTerrain.AsSpan().CopyTo(_windTerrainStaging.GetMappedSpan<Vector2>());
            UploadGrid(cmd, _windTerrainStaging.Handle, _windTerrainTex.Image);
        }

        uint f = frameIndex % _framesInFlight;
        var ubo = _stagedParams;
        ubo.PlanetInfo.W = _stagedSeaImpulses.Count;
        // GPU-timeline-ordered inline UBO update (zero host-write race with in-flight graphics frames during compute bypass!)
        vk.CmdUpdateBuffer(cmd, ParamsUbo.Handle, 0, (ulong)Marshal.SizeOf<LocalFluidParamsUbo>(), &ubo);
        BufferMemoryBarrier uboBar = new()
        {
            SType = StructureType.BufferMemoryBarrier,
            SrcAccessMask = AccessFlags.TransferWriteBit,
            DstAccessMask = AccessFlags.UniformReadBit,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Buffer = ParamsUbo.Handle,
            Offset = 0,
            Size = Vk.WholeSize
        };
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.VertexShaderBit | PipelineStageFlags.FragmentShaderBit, 0, 0, null, 1, &uboBar, 0, null);

        if (runSea && _stagedSeaImpulses.Count > 0)
        {
            var seaDst = _seaImpulseSsbo.GetMappedSpan<GpuFluidImpulse>().Slice((int)(f * MaxImpulses), MaxImpulses);
            for (int i = 0; i < _stagedSeaImpulses.Count; i++) seaDst[i] = _stagedSeaImpulses[i];
        }
        if (_stagedWindImpulses.Count > 0)
        {
            var windDst = _windImpulseSsbo.GetMappedSpan<GpuFluidImpulse>().Slice((int)(f * MaxImpulses), MaxImpulses);
            for (int i = 0; i < _stagedWindImpulses.Count; i++) windDst[i] = _stagedWindImpulses[i];
        }

        float clear = _pendingClear ? 1f : 0f;
        _pendingClear = false;
        const uint wg = GridSize / 16u; // 8x8 = 64 workgroups

        // --- Substep 0: Ping (ShaderReadOnly) -> Pong (General); sea & wind run in parallel with no stall between them! ---
        if (runSea) VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _seaPong.Image, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.General);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _windPong.Image, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.General);

        if (runSea)
            _seaCompute.Run(cmd, f * 2u + 0u, "Assets/Shaders/local_sea.comp", new SimPush { Substep = 0u, SubDt = _stagedDt * 0.5f, ClearFlag = clear, ImpulseCount = (uint)_stagedSeaImpulses.Count }, wg, wg, 1u);
        _windCompute.Run(cmd, f * 2u + 0u, "Assets/Shaders/local_wind.comp", new SimPush { Substep = 0u, SubDt = _stagedDt, ClearFlag = clear, ImpulseCount = (uint)_stagedWindImpulses.Count }, wg, wg, 1u, barrier: !runSea);

        // --- Substep 1: Pong (ShaderReadOnly) -> Ping (General) -> Ping (ShaderReadOnly) ---
        if (runSea)
        {
            VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _seaPong.Image, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
            VulkanBarrierHelper.TransitionImageLayout(vk, cmd, SeaTexture.Image, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.General);
        }
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _windPong.Image, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, WindTexture.Image, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.General);

        if (runSea)
            _seaCompute.Run(cmd, f * 2u + 1u, "Assets/Shaders/local_sea.comp", new SimPush { Substep = 1u, SubDt = _stagedDt * 0.5f, ClearFlag = clear, ImpulseCount = 0u }, wg, wg, 1u);
        _windCompute.Run(cmd, f * 2u + 1u, "Assets/Shaders/local_wind.comp", new SimPush { Substep = 1u, SubDt = _stagedDt, ClearFlag = clear, ImpulseCount = 0u }, wg, wg, 1u, barrier: !runSea);

        if (runSea) VulkanBarrierHelper.TransitionImageLayout(vk, cmd, SeaTexture.Image, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, WindTexture.Image, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
    }

    private unsafe void UploadGrid(CommandBuffer cmd, Silk.NET.Vulkan.Buffer src, Image dst)
    {
        var vk = _vulkan.Vk;
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, dst, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferDstOptimal);
        BufferImageCopy copy = new()
        {
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageExtent = new Extent3D(GridSize, GridSize, 1)
        };
        vk.CmdCopyBufferToImage(cmd, src, dst, ImageLayout.TransferDstOptimal, 1, &copy);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, dst, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
    }

    public void Dispose()
    {
        _seaCompute?.Dispose();
        _windCompute?.Dispose();
        _seaTerrainStaging?.Dispose();
        _windTerrainStaging?.Dispose();
        _seaImpulseSsbo?.Dispose();
        _windImpulseSsbo?.Dispose();
        ParamsUbo?.Dispose();
    }
}
