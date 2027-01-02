using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Ghost of Tsushima / LabLeakInteractive–style 3-ring GPU-driven opaque 3D Cubic-Bezier grass pass.
/// <list type="number">
/// <item>Uploads dual-cascade 128×128 curved-planet height + biome/zone snapshots asynchronously (Near 64 m + Far 420 m).</item>
/// <item>Dispatches <c>grass_cull.comp</c> 3 times (Near 15v 0–20 m, Mid 9v 16–68 m, Far 3v 60–195 m) using tight
/// frustum-wedge grids, graduated distance thinning + dynamic width compensation, CubeSphere Spatial-Hash
/// <see cref="SurfaceInteractionPass"/> trampling, and workgroup shared-memory compaction (1 global atomicAdd / 256 threads).</item>
/// <item>Draws up to 327,680 live opaque curved 3D blades in 3 <c>vkCmdDrawIndirect</c> calls (zero discard, full Early-Z).</item>
/// </list>
/// </summary>
public sealed class GrassPass : EngineClass, IDisposable
{
    public const string PipelineId = "grass_blades";
    public const string DescriptorLayoutId = "grass";

    public const int SnapshotSize = 256;
    public const float NearPatchSizeMeters = 76f;
    public const float FarPatchSizeMeters = 420f;
    public const int MaxMaskZones = 512;
    public const int MaskGridDim = 16;
    public const int MaskGridHeaderCount = MaskGridDim * MaskGridDim * 2; // 256 Near cells + 256 Far cells
    public const int MaskGridMaxEntries = 8192;
    public const int MaskGridTotalUints = MaskGridHeaderCount + MaskGridMaxEntries;

    public const int MaxNearBlades = 163840;
    public const int MaxMidBlades = 98304;
    public const int MaxFarBlades = 65536;
    public const int MaxTotalBlades = MaxNearBlades + MaxMidBlades + MaxFarBlades; // 327,680 live blades/frame

    public const uint NearVertexCount = 15u;
    public const uint MidVertexCount = 9u;
    public const uint FarVertexCount = 3u;
    private const uint RingCount = 3u;

    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private VulkanTextureManager _textures = default!;
    [Dependency] private SurfaceInteractionPass _interaction = default!;
    [Dependency] private LocalFluidPass _localFluid = default!;

    [StructLayout(LayoutKind.Sequential)]
    public struct GpuGrassBlade
    {
        public Vector4 PosHeight;
        public Vector4 DirWidth;
        public Vector4 UpAndBend;
        public Vector4 PushPhase;
        public Vector4 WindAndGust;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DrawIndirectCmd
    {
        public uint VertexCount;
        public uint InstanceCount;
        public uint FirstVertex;
        public uint FirstInstance;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GpuGrassMaskZone
    {
        public Vector4 CenterAndBoundR;     // xyz = localCenter - patchOriginInPlanet (m), w = boundingRadius
        public Vector4 InvRot;              // xyzw = inverse local rotation quaternion
        public Vector4 HalfExtentsAndShape; // xyz = halfExtents (m), w = shape (0=Sphere, 1=Cylinder, 2=Box)
        public Vector4 Params;              // x = radius, y = falloff, z = densityMultiplier, w = scaleMultiplier
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct GrassCullUbo
    {
        public Vector4 Frustum0, Frustum1, Frustum2, Frustum3, Frustum4, Frustum5;
        public Vector4 PatchAnchorRelCam;    // xyz, w = snapshotSizeMeters
        public Vector4 PatchOriginInPlanet;  // xyz, w = planetRadius
        public Vector4 PatchTanU;            // xyz, w = ringMode (0 = Near, 1 = Mid, 2 = Far)
        public Vector4 PatchTanV;            // xyz, w = spacingMeters
        public Vector4 PatchUp;              // xyz, w = gridCountX
        public Vector4 PlanetToWorldQuat;    // xyzw
        public Vector4 GridSnappedOrigin;    // xy = snapped cell origin, z = innerR, w = outerR
        public uint InteractTilesPerSide;
        public uint PlanetSeedHash;
        public uint MaxInstances;
        public uint BaseInstanceOffset;
        public uint GridCountX;
        public uint GridCountY;
        public int HashOffsetX;
        public int HashOffsetY;
        public uint MaskZoneCount;
        public uint _pad0, _pad1, _pad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GrassPushConstants
    {
        public Matrix4x4 ViewProj;
        public Vector4 WindParams; // x = time, y = windStrength, z = lodMode (0=Near, 1=Mid, 2=Far), w = 0
        public Vector4 BaseColorA; // lush linear grass base
        public Vector4 TipColorA;  // sunlit linear grass tip
    }

    private VulkanBuffer _bladeSsbo = null!;
    private VulkanBuffer _indirectBuf = null!;
    private VulkanBuffer _maskZonesSsbo = null!;
    private VulkanBuffer _maskGridSsbo = null!;
    private VulkanBuffer _cullUboNear = null!;
    private VulkanBuffer _cullUboMid = null!;
    private VulkanBuffer _cullUboFar = null!;
    private VulkanBuffer[] _nearHeightStaging = Array.Empty<VulkanBuffer>();
    private VulkanBuffer[] _nearBiomeStaging = Array.Empty<VulkanBuffer>();
    private VulkanBuffer[] _farHeightStaging = Array.Empty<VulkanBuffer>();
    private VulkanBuffer[] _farBiomeStaging = Array.Empty<VulkanBuffer>();

    private VulkanTextureAsset[] _nearHeightTex = Array.Empty<VulkanTextureAsset>();
    private VulkanTextureAsset[] _nearBiomeTex = Array.Empty<VulkanTextureAsset>();
    private VulkanTextureAsset[] _farHeightTex = Array.Empty<VulkanTextureAsset>();
    private VulkanTextureAsset[] _farBiomeTex = Array.Empty<VulkanTextureAsset>();

    private ComputeProgram _compute = null!;
    private DescriptorPool _drawPool;
    private DescriptorSet[] _drawSets = Array.Empty<DescriptorSet>();
    private uint _framesInFlight = 2;

    private uint _hasSnapshotMask;
    private uint _texturesInitializedMask;
    private uint _pendingUploadMask;
    private bool _cullStaged;
    private bool _cullRecordedThisFrame;
    private bool _missingPipelineWarned;

    private Vector4[]? _pendingNearHeights;
    private byte[]? _pendingNearBiomes;
    private Vector4[]? _pendingFarHeights;
    private byte[]? _pendingFarBiomes;
    private GpuGrassMaskZone[]? _pendingMaskZones;
    private int _pendingMaskZoneCount;
    private uint[]? _pendingMaskGrid;

    private GrassCullUbo _stagedNear, _stagedMid, _stagedFar;
    private uint _stagedNearGx, _stagedNearGy;
    private uint _stagedMidGx, _stagedMidGy;
    private uint _stagedFarGx, _stagedFarGy;

    /// <summary>Live blade counts read back from the previous completed frame's indirect buffer (zero GPU stall).</summary>
    public uint LastNearBladeCount { get; private set; }
    public uint LastMidBladeCount { get; private set; }
    public uint LastFarBladeCount { get; private set; }

    public unsafe void Initialize(uint framesInFlight = 2)
    {
        _framesInFlight = Math.Max(1u, framesInFlight);

        _bladeSsbo = _buffer.CreateBuffer(
            size: _framesInFlight * (ulong)(MaxTotalBlades * Marshal.SizeOf<GpuGrassBlade>()),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.DeviceLocalBit);

        _indirectBuf = _buffer.CreateBuffer(
            size: _framesInFlight * RingCount * (ulong)Marshal.SizeOf<DrawIndirectCmd>(),
            usage: BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        ulong frameMaskBytes = (ulong)(MaxMaskZones * Marshal.SizeOf<GpuGrassMaskZone>());
        _maskZonesSsbo = _buffer.CreateBuffer(
            size: _framesInFlight * frameMaskBytes,
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        ulong frameMaskGridBytes = (ulong)(MaskGridTotalUints * sizeof(uint));
        _maskGridSsbo = _buffer.CreateBuffer(
            size: _framesInFlight * frameMaskGridBytes,
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _maskGridSsbo.GetMappedSpan<uint>().Clear();

        ulong uboSize = (ulong)Marshal.SizeOf<GrassCullUbo>();
        _cullUboNear = _buffer.CreateBuffer(_framesInFlight * uboSize, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _cullUboMid  = _buffer.CreateBuffer(_framesInFlight * uboSize, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _cullUboFar  = _buffer.CreateBuffer(_framesInFlight * uboSize, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        ulong hBytes = (ulong)(SnapshotSize * SnapshotSize * 16);
        ulong bBytes = (ulong)(SnapshotSize * SnapshotSize * 4);
        _nearHeightStaging = new VulkanBuffer[_framesInFlight];
        _nearBiomeStaging  = new VulkanBuffer[_framesInFlight];
        _farHeightStaging  = new VulkanBuffer[_framesInFlight];
        _farBiomeStaging   = new VulkanBuffer[_framesInFlight];
        _nearHeightTex = new VulkanTextureAsset[_framesInFlight];
        _nearBiomeTex  = new VulkanTextureAsset[_framesInFlight];
        _farHeightTex  = new VulkanTextureAsset[_framesInFlight];
        _farBiomeTex   = new VulkanTextureAsset[_framesInFlight];
        for (uint f = 0; f < _framesInFlight; f++)
        {
            _nearHeightStaging[f] = _buffer.CreateBuffer(hBytes, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            _nearBiomeStaging[f]  = _buffer.CreateBuffer(bBytes, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            _farHeightStaging[f]  = _buffer.CreateBuffer(hBytes, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            _farBiomeStaging[f]   = _buffer.CreateBuffer(bBytes, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            _nearHeightTex[f] = _textures.CreateStorageTexture(SnapshotSize, SnapshotSize, Format.R32G32B32A32Sfloat, Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);
            _nearBiomeTex[f]  = _textures.CreateStorageTexture(SnapshotSize, SnapshotSize, Format.R8G8B8A8Unorm,      Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);
            _farHeightTex[f]  = _textures.CreateStorageTexture(SnapshotSize, SnapshotSize, Format.R32G32B32A32Sfloat, Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);
            _farBiomeTex[f]   = _textures.CreateStorageTexture(SnapshotSize, SnapshotSize, Format.R8G8B8A8Unorm,      Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);
        }

        // 3 descriptor sets per frame in flight: (f*3 + 0)=Near (Near cascade[f]), (f*3 + 1)=Mid (Far cascade[f]), (f*3 + 2)=Far (Far cascade[f])
        _compute = new ComputeProgram(_vulkan, sets: _framesInFlight * RingCount, pushSize: 16,
            DescriptorType.StorageBuffer,        // 0: BladeBuffer
            DescriptorType.StorageBuffer,        // 1: IndirectBuffer (this frame's 3 commands)
            DescriptorType.CombinedImageSampler, // 2: u_HeightTex
            DescriptorType.CombinedImageSampler, // 3: u_BiomeTex
            DescriptorType.StorageBuffer,        // 4: InteractionHashTable
            DescriptorType.CombinedImageSampler, // 5: InteractionAtlas
            DescriptorType.UniformBuffer,        // 6: GrassCullParams
            DescriptorType.CombinedImageSampler, // 7: u_LocalWind
            DescriptorType.UniformBuffer,        // 8: LocalFluidParams
            DescriptorType.StorageBuffer,        // 9: Analytical MaskZoneBuffer (blade-perfect house/road/alley SDFs!)
            DescriptorType.StorageBuffer);       // 10: 16x16 Spatial MaskGridBuffer (O(1) cell lookup!)

        ulong frameBladeBytes = (ulong)(MaxTotalBlades * Marshal.SizeOf<GpuGrassBlade>());
        ulong frameIndBytes = RingCount * (ulong)Marshal.SizeOf<DrawIndirectCmd>();

        var vk = _vulkan.Vk;
        var writes = stackalloc WriteDescriptorSet[11];
        for (uint f = 0; f < _framesInFlight; f++)
        {
            for (uint r = 0; r < RingCount; r++)
            {
                uint setIdx = f * RingCount + r;
                DescriptorSet set = _compute.Sets[setIdx];

                var hTex = r == 0u ? _nearHeightTex[f] : _farHeightTex[f];
                var bTex = r == 0u ? _nearBiomeTex[f]  : _farBiomeTex[f];
                var uBuf = r == 0u ? _cullUboNear : (r == 1u ? _cullUboMid : _cullUboFar);

                DescriptorBufferInfo bInfo = new() { Buffer = _bladeSsbo.Handle, Offset = f * frameBladeBytes, Range = frameBladeBytes };
                DescriptorBufferInfo iInfo = new() { Buffer = _indirectBuf.Handle, Offset = f * frameIndBytes, Range = frameIndBytes };
                DescriptorImageInfo hInfo = new() { Sampler = hTex.Sampler, ImageView = hTex.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorImageInfo bioInfo = new() { Sampler = bTex.Sampler, ImageView = bTex.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorBufferInfo hashInfo = new() { Buffer = _interaction.HashTableSsbo.Handle, Offset = 0, Range = _interaction.HashTableSsbo.Size };
                DescriptorImageInfo atlasInfo = new() { Sampler = _interaction.AtlasTexture.Sampler, ImageView = _interaction.AtlasTexture.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorBufferInfo uInfo = new() { Buffer = uBuf.Handle, Offset = f * uboSize, Range = uboSize };
                DescriptorImageInfo windInfo = new() { Sampler = _localFluid.WindTexture.Sampler, ImageView = _localFluid.WindTexture.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorBufferInfo fluidInfo = new() { Buffer = _localFluid.ParamsUbo.Handle, Offset = 0, Range = _localFluid.ParamsUbo.Size };
                DescriptorBufferInfo maskInfo = new() { Buffer = _maskZonesSsbo.Handle, Offset = f * frameMaskBytes, Range = frameMaskBytes };
                DescriptorBufferInfo gridInfo = new() { Buffer = _maskGridSsbo.Handle, Offset = f * frameMaskGridBytes, Range = frameMaskGridBytes };

                writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfo };
                writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &iInfo };
                writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &hInfo };
                writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &bioInfo };
                writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &hashInfo };
                writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &atlasInfo };
                writes[6] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &uInfo };
                writes[7] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &windInfo };
                writes[8] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 8, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &fluidInfo };
                writes[9] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 9, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &maskInfo };
                writes[10] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 10, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &gridInfo };
                vk.UpdateDescriptorSets(_vulkan.Device, 11, writes, 0, null);
            }
        }

        DescriptorPoolSize poolSize = new() { Type = DescriptorType.StorageBuffer, DescriptorCount = _framesInFlight };
        DescriptorPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = _framesInFlight,
            PoolSizeCount = 1,
            PPoolSizes = &poolSize
        };
        if (vk.CreateDescriptorPool(_vulkan.Device, &poolInfo, null, out _drawPool) != Result.Success)
            throw new Exception("[GrassPass] Failed to create draw descriptor pool.");

        _drawSets = new DescriptorSet[_framesInFlight];
    }

    public void QueueSnapshotUpload(
        Vector4[] nearHeights, byte[] nearBiomes,
        Vector4[] farHeights, byte[] farBiomes,
        GpuGrassMaskZone[] maskZones, int maskZoneCount,
        uint[] maskGrid)
    {
        _pendingNearHeights = nearHeights;
        _pendingNearBiomes  = nearBiomes;
        _pendingFarHeights  = farHeights;
        _pendingFarBiomes   = farBiomes;
        _pendingMaskZones   = maskZones;
        _pendingMaskZoneCount = Math.Clamp(maskZoneCount, 0, MaxMaskZones);
        _pendingMaskGrid    = maskGrid;
        _pendingUploadMask = (1u << (int)_framesInFlight) - 1u;
    }

    public void StageFrame(
        in GrassCullUbo nearUbo, uint nearGx, uint nearGy,
        in GrassCullUbo midUbo,  uint midGx,  uint midGy,
        in GrassCullUbo farUbo,  uint farGx,  uint farGy)
    {
        _stagedNear = nearUbo; _stagedNearGx = nearGx; _stagedNearGy = nearGy;
        _stagedMid  = midUbo;  _stagedMidGx  = midGx;  _stagedMidGy  = midGy;
        _stagedFar  = farUbo;  _stagedFarGx  = farGx;  _stagedFarGy  = farGy;
        _cullStaged = true;
    }

    public void StageEmpty() => _cullStaged = false;

    /// <summary>Runs outside the G-buffer render pass (right after SurfaceInteractionPass.Record).</summary>
    public unsafe void RecordCompute(CommandBuffer cmd, uint frameIndex)
    {
        _cullRecordedThisFrame = false;
        uint f = frameIndex % _framesInFlight;

        // Read back completed counts from this frame slot before resetting them (fence already waited!)
        var indSpan = _indirectBuf.GetMappedSpan<DrawIndirectCmd>();
        int baseCmd = (int)(f * RingCount);
        LastNearBladeCount = indSpan[baseCmd + 0].InstanceCount;
        LastMidBladeCount  = indSpan[baseCmd + 1].InstanceCount;
        LastFarBladeCount  = indSpan[baseCmd + 2].InstanceCount;

        uint fBit = 1u << (int)f;
        // Upload new dual-cascade 128x128 snapshots into THIS frame-in-flight's dedicated texture set (fence already waited!)
        if ((_pendingUploadMask & fBit) != 0u && _pendingNearHeights != null && _pendingNearBiomes != null && _pendingFarHeights != null && _pendingFarBiomes != null)
        {
            _pendingUploadMask &= ~fBit;
            _pendingNearHeights.AsSpan().CopyTo(_nearHeightStaging[f].GetMappedSpan<Vector4>());
            _pendingNearBiomes.AsSpan().CopyTo(_nearBiomeStaging[f].GetMappedSpan<byte>());
            _pendingFarHeights.AsSpan().CopyTo(_farHeightStaging[f].GetMappedSpan<Vector4>());
            _pendingFarBiomes.AsSpan().CopyTo(_farBiomeStaging[f].GetMappedSpan<byte>());
            if (_pendingMaskZones != null && _pendingMaskZoneCount > 0)
            {
                var dstMask = _maskZonesSsbo.GetMappedSpan<GpuGrassMaskZone>().Slice((int)(f * MaxMaskZones), MaxMaskZones);
                _pendingMaskZones.AsSpan(0, _pendingMaskZoneCount).CopyTo(dstMask);
            }
            var dstGrid = _maskGridSsbo.GetMappedSpan<uint>().Slice((int)(f * MaskGridTotalUints), MaskGridTotalUints);
            if (_pendingMaskGrid != null && _pendingMaskGrid.Length >= MaskGridTotalUints)
                _pendingMaskGrid.AsSpan(0, MaskGridTotalUints).CopyTo(dstGrid);
            else
                dstGrid.Slice(0, MaskGridHeaderCount).Clear();

            var prevLayout = (_texturesInitializedMask & fBit) != 0u ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined;
            _texturesInitializedMask |= fBit;

            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _nearHeightTex[f].Image, prevLayout, ImageLayout.TransferDstOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _nearBiomeTex[f].Image,  prevLayout, ImageLayout.TransferDstOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _farHeightTex[f].Image,  prevLayout, ImageLayout.TransferDstOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _farBiomeTex[f].Image,   prevLayout, ImageLayout.TransferDstOptimal);

            BufferImageCopy region = new()
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageExtent = new Extent3D(SnapshotSize, SnapshotSize, 1)
            };
            _vulkan.Vk.CmdCopyBufferToImage(cmd, _nearHeightStaging[f].Handle, _nearHeightTex[f].Image, ImageLayout.TransferDstOptimal, 1, &region);
            _vulkan.Vk.CmdCopyBufferToImage(cmd, _nearBiomeStaging[f].Handle,  _nearBiomeTex[f].Image,  ImageLayout.TransferDstOptimal, 1, &region);
            _vulkan.Vk.CmdCopyBufferToImage(cmd, _farHeightStaging[f].Handle,  _farHeightTex[f].Image,  ImageLayout.TransferDstOptimal, 1, &region);
            _vulkan.Vk.CmdCopyBufferToImage(cmd, _farBiomeStaging[f].Handle,   _farBiomeTex[f].Image,   ImageLayout.TransferDstOptimal, 1, &region);

            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _nearHeightTex[f].Image, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _nearBiomeTex[f].Image,  ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _farHeightTex[f].Image,  ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _farBiomeTex[f].Image,   ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            _hasSnapshotMask |= fBit;
        }

        if ((_hasSnapshotMask & fBit) == 0u || !_cullStaged) return;

        // Reset indirect commands for this frame slot
        indSpan[baseCmd + 0] = new DrawIndirectCmd { VertexCount = NearVertexCount, InstanceCount = 0u, FirstVertex = 0u, FirstInstance = 0u };
        indSpan[baseCmd + 1] = new DrawIndirectCmd { VertexCount = MidVertexCount,  InstanceCount = 0u, FirstVertex = 0u, FirstInstance = (uint)MaxNearBlades };
        indSpan[baseCmd + 2] = new DrawIndirectCmd { VertexCount = FarVertexCount,  InstanceCount = 0u, FirstVertex = 0u, FirstInstance = (uint)(MaxNearBlades + MaxMidBlades) };

        _cullUboNear.GetMappedSpan<GrassCullUbo>()[(int)f] = _stagedNear;
        _cullUboMid.GetMappedSpan<GrassCullUbo>()[(int)f]  = _stagedMid;
        _cullUboFar.GetMappedSpan<GrassCullUbo>()[(int)f]  = _stagedFar;

        Vector4 dummyPush = Vector4.Zero;
        // All 3 grass culling rings write disjoint SSBO/indirect ranges -> dispatch in parallel without inter-ring GPU stalls!
        bool dispatched = false;
        if (_stagedNearGx > 0 && _stagedNearGy > 0)
        {
            _compute.Run(cmd, f * RingCount + 0u, "Assets/Shaders/grass_cull.comp", dummyPush, (_stagedNearGx + 15u) / 16u, (_stagedNearGy + 15u) / 16u, barrier: true);
            dispatched = true;
        }
        if (_stagedMidGx > 0 && _stagedMidGy > 0)
        {
            _compute.Run(cmd, f * RingCount + 1u, "Assets/Shaders/grass_cull.comp", dummyPush, (_stagedMidGx + 15u) / 16u, (_stagedMidGy + 15u) / 16u, barrier: !dispatched);
            dispatched = true;
        }
        if (_stagedFarGx > 0 && _stagedFarGy > 0)
            _compute.Run(cmd, f * RingCount + 2u, "Assets/Shaders/grass_cull.comp", dummyPush, (_stagedFarGx + 15u) / 16u, (_stagedFarGy + 15u) / 16u, barrier: !dispatched);

        // Barrier: Compute shader writes -> DrawIndirect command read & Vertex shader SSBO read
        MemoryBarrier barrier = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderWriteBit,
            DstAccessMask = AccessFlags.IndirectCommandReadBit | AccessFlags.ShaderReadBit
        };
        _vulkan.Vk.CmdPipelineBarrier(cmd,
            PipelineStageFlags.ComputeShaderBit,
            PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.VertexShaderBit,
            0, 1, &barrier, 0, null, 0, null);

        _cullRecordedThisFrame = true;
    }

    /// <summary>Draws all surviving Near + Mid + Far opaque 3D Bezier blades in 3 vkCmdDrawIndirect calls inside the G-buffer pass.</summary>
    public unsafe void Draw(CommandBuffer cmd, uint frameIndex, Matrix4x4 viewFromEye, float timeSeconds)
    {
        if (!_cullRecordedThisFrame) return;
        EnsureDrawSets();
        uint f = frameIndex % _framesInFlight;
        if (_drawSets[f].Handle == 0) return;

        if (!_pipeline.TryGetPipeline(PipelineId, out var pipe))
        {
            if (!_missingPipelineWarned) { _missingPipelineWarned = true; LogWarning("[GrassPass] Missing 'grass_blades' pipeline."); }
            return;
        }

        var vk = _vulkan.Vk;
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipe.Pipeline);
        DescriptorSet set = _drawSets[f];
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipe.PipelineLayout, 0, 1, &set, 0, null);

        ulong cmdSize = (ulong)Marshal.SizeOf<DrawIndirectCmd>();
        ulong baseOffset = f * RingCount * cmdSize;

        // Near LOD: 15-vert sweeping Cubic-Bezier blades (0..20 m)
        var push = new GrassPushConstants
        {
            ViewProj = viewFromEye,
            WindParams = new Vector4(timeSeconds, 0.28f, 0f, 0f),
            BaseColorA = new Vector4(0.048f, 0.105f, 0.042f, 1f),
            TipColorA  = new Vector4(0.115f, 0.195f, 0.078f, 1f)
        };
        vk.CmdPushConstants(cmd, pipe.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(GrassPushConstants), &push);
        vk.CmdDrawIndirect(cmd, _indirectBuf.Handle, baseOffset, 1, (uint)cmdSize);

        // Mid LOD: 9-vert curved blades (16..68 m)
        push.WindParams.Z = 1f;
        vk.CmdPushConstants(cmd, pipe.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(GrassPushConstants), &push);
        vk.CmdDrawIndirect(cmd, _indirectBuf.Handle, baseOffset + cmdSize, 1, (uint)cmdSize);

        // Far LOD: 3-vert wide horizon blades (60..195 m)
        push.WindParams.Z = 2f;
        vk.CmdPushConstants(cmd, pipe.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(GrassPushConstants), &push);
        vk.CmdDrawIndirect(cmd, _indirectBuf.Handle, baseOffset + 2ul * cmdSize, 1, (uint)cmdSize);
    }

    private unsafe void EnsureDrawSets()
    {
        if (_drawSets.Length == 0 || _drawSets[0].Handle != 0) return;
        if (!_pipeline.DescriptorSetLayouts.TryGetValue(DescriptorLayoutId, out var layout)) return;

        ulong frameBladeBytes = (ulong)(MaxTotalBlades * Marshal.SizeOf<GpuGrassBlade>());
        for (uint f = 0; f < _framesInFlight; f++)
        {
            DescriptorSetAllocateInfo alloc = new()
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _drawPool,
                DescriptorSetCount = 1,
                PSetLayouts = &layout
            };
            if (_vulkan.Vk.AllocateDescriptorSets(_vulkan.Device, &alloc, out _drawSets[f]) != Result.Success) return;

            DescriptorBufferInfo bInfo = new() { Buffer = _bladeSsbo.Handle, Offset = f * frameBladeBytes, Range = frameBladeBytes };
            WriteDescriptorSet write = new()
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _drawSets[f],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &bInfo
            };
            _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
        }
    }

    public unsafe void Dispose()
    {
        if (_drawPool.Handle != 0) { _vulkan.Vk.DestroyDescriptorPool(_vulkan.Device, _drawPool, null); _drawPool = default; }
        _compute?.Dispose();
        _bladeSsbo?.Dispose();
        _indirectBuf?.Dispose();
        _maskZonesSsbo?.Dispose();
        _maskGridSsbo?.Dispose();
        _cullUboNear?.Dispose();
        _cullUboMid?.Dispose();
        _cullUboFar?.Dispose();
        foreach (var b in _nearHeightStaging) b?.Dispose();
        foreach (var b in _nearBiomeStaging) b?.Dispose();
        foreach (var b in _farHeightStaging) b?.Dispose();
        foreach (var b in _farBiomeStaging) b?.Dispose();
        foreach (var t in _nearHeightTex) t?.Dispose();
        foreach (var t in _nearBiomeTex) t?.Dispose();
        foreach (var t in _farHeightTex) t?.Dispose();
        foreach (var t in _farBiomeTex) t?.Dispose();
    }
}
