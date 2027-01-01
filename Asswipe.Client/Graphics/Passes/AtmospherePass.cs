using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Ground;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Client.Graphics.Passes;

public enum SkyQuality : byte { Off, Low, High }

/// <summary>What the sky is drawn from this frame: one planet's air, where the camera is in it, and the sun.</summary>
/// <param name="Centre">Planet centre (world).</param>
/// <param name="Camera">Camera from the planet centre.</param>
/// <param name="SunDirection">Unit, toward the sun.</param>
/// <param name="SunLight">Sunlight above the air, in the engine's light units.</param>
public readonly record struct SkyView(AtmosphereOptics Air, Vector3 Centre, Vector3 Camera, Vector3 SunDirection, Vector3 SunLight);

/// <summary>What else is up there this frame.</summary>
/// <param name="Sights">Suns, planets and moons around the camera.</param>
/// <param name="ToStars">The turn from the world's axes to those of the stars.</param>
/// <param name="SunLight">Sunlight where the camera is, in the engine's light units.</param>
/// <param name="Stars">How bright the stars are (0 is none).</param>
/// <param name="Glint">How much brighter than real a planet too small to see as a disc is.</param>
public readonly record struct SpaceView(IReadOnlyList<SkySight> Sights, Quaternion ToStars, Vector3 SunLight, float Stars, float Glint)
{
    /// <summary>There are only stars in it, which light nothing.</summary>
    public bool OnlyStars => Sights.Count == 0;
}

/// <summary>Planet-centric SPOM fallback state for the nearest planet (matching GroundTree patches at far/orbital distances).</summary>
public readonly record struct PlanetSpomView(
    PlanetGround Ground,
    float Relief,
    IReadOnlyList<PlanetSpomBaker.SpomBiome> Biomes,
    Vector3 CameraFromPlanet,
    Quaternion PlanetTurn,
    Vector3 SunDirection,
    Vector3 SunLight);

/// <summary>
/// The sky's lookup tables (Assets/Shaders/atmosphere.comp): transmittance and multiple scattering, redone when the
/// air changes, and the sky view, redone every frame. The lighting pass reads <see cref="Params"/>,
/// <see cref="Transmittance"/> and <see cref="Sky"/> (set 0 bindings 11 to 13) to fill the pixels nothing was drawn
/// on and to redden the sun's light. With <see cref="View"/> null it draws nothing and the sky stays black.
/// </summary>
public sealed unsafe class AtmospherePass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;

    public const int TransmittanceWidth = 256, TransmittanceHeight = 64, MultiScatterSize = 32;
    public const int SkyWidth = 200, SkyHeight = 100;

    public VulkanBuffer Params { get; private set; } = null!;
    public VulkanBuffer Transmittance { get; private set; } = null!;
    public VulkanBuffer MultiScatter { get; private set; } = null!;
    public VulkanBuffer Sky { get; private set; } = null!;
    public StorageImage SpomAlbedoMap { get; private set; } = null!;
    public StorageImage SpomHeightMap { get; private set; } = null!;
    public Sampler SpomSampler { get; private set; }

    public SkyQuality Quality { get; set; } = SkyQuality.High;
    /// <summary>This frame's sky, set by SkySystem; null outside any planet with air.</summary>
    public SkyView? View { get; set; }
    /// <summary>This frame's stars, planets and moons, set by SkySystem; null where there are none.</summary>
    public SpaceView? Space { get; set; }
    /// <summary>This frame's planet SPOM fallback view, set by SkySystem for the nearest planet.</summary>
    public PlanetSpomView? Spom { get; set; }
    /// <summary>Minimum ray start distance (m) for SPOM raymarching when local GroundTree patches cover the near field; 0 in orbital SPOM-only tier.</summary>
    public float SpomMinStartMeters { get; set; }
    /// <summary>True once the 512x256 GPU SPOM atlas for <paramref name="ground"/> has been baked and uploaded.</summary>
    public bool IsSpomReadyFor(PlanetGround? ground) =>
        _initialized && Quality != SkyQuality.Off && ground != null && ReferenceEquals(_spomReadyGround, ground);
    /// <summary>Frames with a sky recorded, and times the air's tables were rebuilt (tests, debug).</summary>
    public long FramesRecorded { get; private set; }
    public long TableRebuilds { get; private set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuParams
    {
        public Vector4 Camera, Rayleigh, Mie, Sun, SunLight, Quality, Centre;
        public Vector4 ToStars, SpaceLight;
        /// <summary>How many bodies there are, how bright the stars are, and the glint of planets.</summary>
        public Vector4 Space;
        public fixed float Bodies[MostBodies * 12];
        /// <summary>SPOM far-planet fallback: xyz = camera from planet center (m), w = planet radius (m).</summary>
        public Vector4 SpomOrigin;
        /// <summary>x = lowest (m), y = highest (m), z = seaLevel (m), w = hasWater (1/0).</summary>
        public Vector4 SpomBounds;
        /// <summary>Planet local-to-world rotation quaternion.</summary>
        public Vector4 SpomTurn;
        /// <summary>xyz = world sun direction, w = min ray start distance (m) for near-patch overlap protection.</summary>
        public Vector4 SpomLight;
        /// <summary>rgb = sun irradiance, a = 1 when SPOM atlas is ready for this planet.</summary>
        public Vector4 SpomSunColor;
    }

    /// <summary>One body: where it is from the camera and its size, both in thousands of km; its color and what it is; how it is turned.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuBody
    {
        public Vector4 PositionRadius, ColorKind, Turned;
    }

    /// <summary>As in deferred_lighting.frag.</summary>
    public const int MostBodies = 16;
    private const double Mm = 1e6;

    private DescriptorSetLayout _setLayout;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;
    private DescriptorPool _pool;
    private DescriptorSet _set;
    private AtmosphereOptics? _built;
    /// <summary>How many times brighter the sun itself is than its light on us (PictureEffectsPrototype).</summary>
    public float SunGlow { get; set; } = 2f;

    private bool _drawing;
    private bool _initialized;
    private VulkanBuffer? _spomAlbedoStage;
    private VulkanBuffer? _spomHeightStage;
    private PlanetGround? _spomBakeRequestedGround;
    private PlanetGround? _spomReadyGround;
    private Task<PlanetSpomBaker.BakedAtlas>? _spomBakeTask;

    public void Initialize()
    {
        Params = _buffers.CreateBuffer((ulong)sizeof(GpuParams), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit);
        Transmittance = Table(TransmittanceWidth * TransmittanceHeight);
        MultiScatter = Table(MultiScatterSize * MultiScatterSize);
        Sky = Table(SkyWidth * SkyHeight);
        var spomExtent = new Extent2D(PlanetSpomBaker.Width, PlanetSpomBaker.Height);
        SpomAlbedoMap = new StorageImage(_vulkan, spomExtent, Format.R8G8B8A8Unorm);
        SpomHeightMap = new StorageImage(_vulkan, spomExtent, Format.R16G16B16A16Sfloat);
        SamplerCreateInfo spomSamplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge
        };
        if (_vulkan.Vk.CreateSampler(_vulkan.Device, &spomSamplerInfo, null, out var spomSampler) != Result.Success)
            throw new Exception("[AtmospherePass] Failed to create SPOM sampler.");
        SpomSampler = spomSampler;
        _spomAlbedoStage = _buffers.CreateBuffer((ulong)(PlanetSpomBaker.Width * PlanetSpomBaker.Height * 4), BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _spomHeightStage = _buffers.CreateBuffer((ulong)(PlanetSpomBaker.Width * PlanetSpomBaker.Height * 8), BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        CreatePipeline();
        AllocateSet();

        // All zero: SunLight.a = 0 tells the lighting pass there is no air; SPOM maps start in ShaderReadOnlyOptimal.
        CommandBuffer cmd = _buffers.BeginSingleTimeCommands();
        _vulkan.Vk.CmdFillBuffer(cmd, Params.Handle, 0, Vk.WholeSize, 0);
        _vulkan.Vk.CmdFillBuffer(cmd, Transmittance.Handle, 0, Vk.WholeSize, 0);
        _vulkan.Vk.CmdFillBuffer(cmd, Sky.Handle, 0, Vk.WholeSize, 0);
        SpomAlbedoMap.Move(cmd, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal);
        SpomHeightMap.Move(cmd, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal);
        _buffers.EndSingleTimeCommands(cmd);
        _initialized = true;
    }

    private VulkanBuffer Table(int texels) => _buffers.CreateBuffer((ulong)texels * 16ul,
        BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit);

    private void CreatePipeline()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        _setLayout = FoxPipelineFactory.CreateDescriptorSetLayout(vk, device,
            FoxPipelineFactory.Binding(0, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(1, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(2, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(3, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit));

        PushConstantRange range = new() { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = sizeof(uint) };
        DescriptorSetLayout layout = _setLayout;
        PipelineLayoutCreateInfo info = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &layout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &range
        };
        if (vk.CreatePipelineLayout(device, &info, null, out _pipelineLayout) != Result.Success)
            throw new Exception("[AtmospherePass] Failed to create the pipeline layout.");

        using var compiler = new RuntimeShaderCompiler();
        _pipeline = FoxPipelineFactory.CreateComputePipeline(vk, device, _pipelineLayout,
            compiler.LoadShaderFromFile("Assets/Shaders/atmosphere.comp", ShaderKind.ComputeShader));
    }

    private void AllocateSet()
    {
        var vk = _vulkan.Vk;
        DescriptorPoolSize size = new() { Type = DescriptorType.StorageBuffer, DescriptorCount = 4 };
        DescriptorPoolCreateInfo poolInfo = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 1, PPoolSizes = &size };
        if (vk.CreateDescriptorPool(_vulkan.Device, &poolInfo, null, out _pool) != Result.Success)
            throw new Exception("[AtmospherePass] Failed to create the descriptor pool.");
        DescriptorSetLayout layout = _setLayout;
        DescriptorSetAllocateInfo alloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &layout };
        if (vk.AllocateDescriptorSets(_vulkan.Device, &alloc, out _set) != Result.Success)
            throw new Exception("[AtmospherePass] Failed to allocate the descriptor set.");

        DescriptorBufferInfo* infos = stackalloc DescriptorBufferInfo[4];
        infos[0] = new DescriptorBufferInfo { Buffer = Params.Handle, Offset = 0, Range = Vk.WholeSize };
        infos[1] = new DescriptorBufferInfo { Buffer = Transmittance.Handle, Offset = 0, Range = Vk.WholeSize };
        infos[2] = new DescriptorBufferInfo { Buffer = MultiScatter.Handle, Offset = 0, Range = Vk.WholeSize };
        infos[3] = new DescriptorBufferInfo { Buffer = Sky.Handle, Offset = 0, Range = Vk.WholeSize };
        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[4];
        for (int b = 0; b < 4; b++)
            writes[b] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _set,
                DstBinding = (uint)b,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &infos[b]
            };
        vk.UpdateDescriptorSets(_vulkan.Device, 4, writes, 0, null);
    }

    /// <summary>Records this frame's tables, outside any rendering pass and before the lighting pass.</summary>
    public void Record(CommandBuffer cmd)
    {
        if (!_initialized) return;
        SkyView? view = Quality == SkyQuality.Off ? null : View;
        // Already told the lighting pass there is no air: nothing to do.
        SpaceView? space = Quality == SkyQuality.Off ? null : Space;
        PlanetSpomView? spom = Quality == SkyQuality.Off ? null : Spom;
        if (view == null && space == null && spom == null && !_drawing) return;

        var vk = _vulkan.Vk;
        if (spom is { } sp)
        {
            if (!ReferenceEquals(sp.Ground, _spomBakeRequestedGround))
            {
                var g = sp.Ground;
                float rel = sp.Relief;
                var bList = sp.Biomes;
                _spomBakeRequestedGround = g;
                _spomBakeTask = Task.Run(() => PlanetSpomBaker.Bake(g, rel, bList));
            }
            if (_spomBakeTask is { IsCompletedSuccessfully: true } done
                && ReferenceEquals(_spomBakeRequestedGround, sp.Ground)
                && !ReferenceEquals(_spomReadyGround, sp.Ground))
            {
                UploadSpomAtlas(cmd, done.Result);
                _spomReadyGround = sp.Ground;
            }
        }

        GpuParams p = default;
        if (view is { } v)
        {
            AtmosphereOptics air = v.Air;
            bool low = Quality == SkyQuality.Low;
            p.Camera = new Vector4(v.Camera, air.Ground);
            p.Rayleigh = new Vector4(air.Rayleigh, air.RayleighHeight);
            p.Mie = new Vector4(air.MieScattering, air.MieExtinction, air.MieHeight, air.MieG);
            p.Sun = new Vector4(v.SunDirection, air.Top);
            p.SunLight = new Vector4(v.SunLight, 1f);
            // The paper's phone sizes on low.
            p.Quality = new Vector4(low ? 96 : SkyWidth, low ? 50 : SkyHeight, low ? 8 : 30, 0f);
            p.Centre = new Vector4(v.Centre, air.SurfaceRadius > 0f ? air.SurfaceRadius : air.Ground);
        }

        p.Quality.W = SunGlow;

        if (space is { } s)
        {
            var bodies = (GpuBody*)p.Bodies;
            int count = Math.Min(s.Sights.Count, MostBodies);
            for (int i = 0; i < count; i++)
            {
                var sight = s.Sights[i];
                bodies[i] = new GpuBody
                {
                    PositionRadius = new Vector4(sight.Direction * (float)(sight.Distance / Mm), (float)(sight.Body.Radius * 1000.0 / Mm)),
                    ColorKind = new Vector4(sight.Body.Color, sight.Home ? 2f : sight.Body.Star ? 1f : 0f),
                    Turned = new Vector4(sight.Turned.X, sight.Turned.Y, sight.Turned.Z, sight.Turned.W)
                };
            }
            p.ToStars = new Vector4(s.ToStars.X, s.ToStars.Y, s.ToStars.Z, s.ToStars.W);
            p.SpaceLight = new Vector4(s.SunLight, 0f);
            p.Space = new Vector4(count, s.Stars, s.Glint, 1f);
        }

        if (spom is { } spData && ReferenceEquals(_spomReadyGround, spData.Ground))
        {
            p.SpomOrigin = new Vector4(spData.CameraFromPlanet, (float)spData.Ground.Radius);
            p.SpomBounds = new Vector4(
                spData.Ground.Lowest,
                spData.Ground.Highest,
                spData.Ground.Climate.HasWater ? spData.Ground.SeaLevelMeters : (spData.Ground.Lowest - 100f),
                spData.Ground.Climate.HasWater ? 1f : 0f);
            p.SpomTurn = new Vector4(spData.PlanetTurn.X, spData.PlanetTurn.Y, spData.PlanetTurn.Z, spData.PlanetTurn.W);
            p.SpomLight = new Vector4(spData.SunDirection, MathF.Max(0f, SpomMinStartMeters));
            p.SpomSunColor = new Vector4(spData.SunLight, 1f);
        }

        // Last frame's lighting pass read these.
        Barrier(cmd, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
            PipelineStageFlags.TransferBit | PipelineStageFlags.ComputeShaderBit, AccessFlags.TransferWriteBit | AccessFlags.ShaderWriteBit);
        vk.CmdUpdateBuffer(cmd, Params.Handle, 0, (ulong)sizeof(GpuParams), &p);
        Barrier(cmd, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit,
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit, AccessFlags.ShaderReadBit);
        _drawing = view != null || space != null || spom != null;
        if (view is not { } sky) return;

        DescriptorSet set = _set;
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, &set, 0, null);
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _pipeline);
        if (_built != sky.Air)
        {
            Stage(cmd, 0, TransmittanceWidth, TransmittanceHeight);
            Stage(cmd, 1, MultiScatterSize, MultiScatterSize);
            _built = sky.Air;
            TableRebuilds++;
        }
        Stage(cmd, 2, (int)p.Quality.X, (int)p.Quality.Y);
        Barrier(cmd, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.FragmentShaderBit, AccessFlags.ShaderReadBit);
        FramesRecorded++;
    }

    private void Stage(CommandBuffer cmd, uint stage, int width, int height)
    {
        _vulkan.Vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, sizeof(uint), &stage);
        _vulkan.Vk.CmdDispatch(cmd, (uint)(width + 7) / 8, (uint)(height + 7) / 8, 1);
        Barrier(cmd, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
    }

    private void Barrier(CommandBuffer cmd, PipelineStageFlags src, AccessFlags srcAccess, PipelineStageFlags dst, AccessFlags dstAccess)
    {
        MemoryBarrier barrier = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess };
        _vulkan.Vk.CmdPipelineBarrier(cmd, src, dst, 0, 1, &barrier, 0, null, 0, null);
    }

    private void UploadSpomAtlas(CommandBuffer cmd, in PlanetSpomBaker.BakedAtlas atlas)
    {
        if (_spomAlbedoStage == null || _spomHeightStage == null) return;
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;

        void* dst = null;
        vk.MapMemory(device, _spomAlbedoStage.Memory, 0, _spomAlbedoStage.Size, 0, &dst);
        fixed (byte* src = atlas.AlbedoRgba8)
            System.Buffer.MemoryCopy(src, dst, (long)_spomAlbedoStage.Size, atlas.AlbedoRgba8.Length);
        vk.UnmapMemory(device, _spomAlbedoStage.Memory);

        vk.MapMemory(device, _spomHeightStage.Memory, 0, _spomHeightStage.Size, 0, &dst);
        fixed (Half* src = atlas.HeightRgba16F)
            System.Buffer.MemoryCopy(src, dst, (long)_spomHeightStage.Size, atlas.HeightRgba16F.Length * sizeof(Half));
        vk.UnmapMemory(device, _spomHeightStage.Memory);

        SpomAlbedoMap.Move(cmd, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferDstOptimal);
        SpomHeightMap.Move(cmd, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferDstOptimal);

        BufferImageCopy region = new()
        {
            BufferOffset = 0,
            BufferRowLength = 0,
            BufferImageHeight = 0,
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageOffset = new Offset3D(0, 0, 0),
            ImageExtent = new Extent3D(PlanetSpomBaker.Width, PlanetSpomBaker.Height, 1)
        };
        vk.CmdCopyBufferToImage(cmd, _spomAlbedoStage.Handle, SpomAlbedoMap.Image, ImageLayout.TransferDstOptimal, 1, &region);
        vk.CmdCopyBufferToImage(cmd, _spomHeightStage.Handle, SpomHeightMap.Image, ImageLayout.TransferDstOptimal, 1, &region);

        SpomAlbedoMap.Move(cmd, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
        SpomHeightMap.Move(cmd, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
    }

    public void Dispose()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        if (_pipeline.Handle != 0) vk.DestroyPipeline(device, _pipeline, null);
        if (_pipelineLayout.Handle != 0) vk.DestroyPipelineLayout(device, _pipelineLayout, null);
        if (_pool.Handle != 0) vk.DestroyDescriptorPool(device, _pool, null);
        if (_setLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, _setLayout, null);
        if (SpomSampler.Handle != 0) vk.DestroySampler(device, SpomSampler, null);
        Params?.Dispose();
        Transmittance?.Dispose();
        MultiScatter?.Dispose();
        Sky?.Dispose();
        SpomAlbedoMap?.Dispose();
        SpomHeightMap?.Dispose();
        _spomAlbedoStage?.Dispose();
        _spomHeightStage?.Dispose();
        _initialized = false;
    }
}
