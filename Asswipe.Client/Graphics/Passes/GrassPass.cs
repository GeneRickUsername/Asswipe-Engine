using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Ghost of Tsushima–style GPU-driven opaque 3D Cubic-Bezier grass pass.
/// <list type="number">
/// <item>Uploads updated 128×128 local curved-planet height + biome/zone snapshots asynchronously via staging copy.</item>
/// <item>Dispatches <c>grass_cull.comp</c> twice (Near 21-vert blades 0–22 m + Mid 9-vert blades 20–54 m), culling
/// frustum, slopes, water, <c>FoliageZone</c>/stamp clearings, reading the CubeSphere Spatial-Hash
/// <see cref="SurfaceInteractionPass"/> trampling atlas, and compacting survivors into indirect draw buffers.</item>
/// <item>Draws up to 131,072 live opaque curved 3D blades in two <c>vkCmdDrawIndirect</c> calls (zero discard, full Early-Z).</item>
/// </list>
/// </summary>
public sealed class GrassPass : EngineClass, IDisposable
{
    public const string PipelineId = "grass_blades";
    public const string DescriptorLayoutId = "grass";

    public const int SnapshotSize = 128;
    public const float PatchSizeMeters = 112f;
    public const int MaxNearBlades = 65536;
    public const int MaxMidBlades = 65536;
    public const int MaxTotalBlades = MaxNearBlades + MaxMidBlades; // 131,072 live blades/frame
    public const uint NearVertexCount = 21u;
    public const uint MidVertexCount = 9u;

    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private VulkanTextureManager _textures = default!;
    [Dependency] private SurfaceInteractionPass _interaction = default!;

    [StructLayout(LayoutKind.Sequential)]
    public struct GpuGrassBlade
    {
        public Vector4 PosHeight;
        public Vector4 DirWidth;
        public Vector4 UpAndBend;
        public Vector4 PushPhase;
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
    public unsafe struct GrassCullUbo
    {
        public Vector4 Frustum0, Frustum1, Frustum2, Frustum3, Frustum4, Frustum5;
        public Vector4 PatchAnchorRelCam;    // xyz, w = patchSizeMeters
        public Vector4 PatchOriginInPlanet;  // xyz, w = planetRadius
        public Vector4 PatchTanU;            // xyz, w = ringMode (0 = Near, 1 = Mid)
        public Vector4 PatchTanV;            // xyz, w = spacingMeters
        public Vector4 PatchUp;              // xyz, w = gridCount
        public Vector4 PlanetToWorldQuat;    // xyzw
        public Vector4 GridSnappedOrigin;    // xy = snapped cell origin, z = innerR, w = outerR
        public uint InteractTilesPerSide;
        public uint PlanetSeedHash;
        public uint MaxInstances;
        public uint BaseInstanceOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GrassPushConstants
    {
        public Matrix4x4 ViewProj;
        public Vector4 WindParams; // x = time, y = windStrength, z = lodMode (0=Near, 1=Mid), w = 0
        public Vector4 BaseColorA; // lush linear grass base
        public Vector4 TipColorA;  // sunlit linear grass tip
    }

    private VulkanBuffer _bladeSsbo = null!;
    private VulkanBuffer _indirectBuf = null!;
    private VulkanBuffer _cullUboNear = null!;
    private VulkanBuffer _cullUboMid = null!;
    private VulkanBuffer _heightStaging = null!;
    private VulkanBuffer _biomeStaging = null!;

    private VulkanTextureAsset _heightTex = null!;
    private VulkanTextureAsset _biomeTex = null!;

    private ComputeProgram _compute = null!;
    private DescriptorPool _drawPool;
    private DescriptorSet[] _drawSets = Array.Empty<DescriptorSet>();
    private uint _framesInFlight = 2;

    private bool _hasSnapshot;
    private bool _texturesInitialized;
    private bool _pendingUpload;
    private bool _cullStaged;
    private bool _cullRecordedThisFrame;
    private bool _missingPipelineWarned;

    private Vector4[]? _pendingHeights;
    private byte[]? _pendingBiomes;
    private GrassCullUbo _stagedNear;
    private GrassCullUbo _stagedMid;
    private uint _stagedNearGrid;
    private uint _stagedMidGrid;

    /// <summary>Live blade counts read back from the previous completed frame's indirect buffer (zero GPU stall).</summary>
    public uint LastNearBladeCount { get; private set; }
    public uint LastMidBladeCount { get; private set; }

    public unsafe void Initialize(uint framesInFlight = 2)
    {
        _framesInFlight = Math.Max(1u, framesInFlight);

        _bladeSsbo = _buffer.CreateBuffer(
            size: _framesInFlight * (ulong)(MaxTotalBlades * Marshal.SizeOf<GpuGrassBlade>()),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.DeviceLocalBit);

        _indirectBuf = _buffer.CreateBuffer(
            size: _framesInFlight * 2ul * (ulong)Marshal.SizeOf<DrawIndirectCmd>(),
            usage: BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        ulong uboSize = (ulong)Marshal.SizeOf<GrassCullUbo>();
        _cullUboNear = _buffer.CreateBuffer(_framesInFlight * uboSize, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _cullUboMid  = _buffer.CreateBuffer(_framesInFlight * uboSize, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        _heightStaging = _buffer.CreateBuffer((ulong)(SnapshotSize * SnapshotSize * 16), BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _biomeStaging  = _buffer.CreateBuffer((ulong)(SnapshotSize * SnapshotSize * 4),  BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        _heightTex = _textures.CreateStorageTexture(SnapshotSize, SnapshotSize, Format.R32G32B32A32Sfloat, Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);
        _biomeTex  = _textures.CreateStorageTexture(SnapshotSize, SnapshotSize, Format.R8G8B8A8Unorm,      Filter.Linear, Filter.Linear, SamplerMipmapMode.Nearest, SamplerAddressMode.ClampToEdge);

        // Two descriptor sets per frame in flight: set (f*2 + 0) = Near ring, set (f*2 + 1) = Mid ring
        _compute = new ComputeProgram(_vulkan, sets: _framesInFlight * 2u, pushSize: 16,
            DescriptorType.StorageBuffer,        // 0: BladeBuffer
            DescriptorType.StorageBuffer,        // 1: IndirectBuffer (this frame's 2 commands)
            DescriptorType.CombinedImageSampler, // 2: u_HeightTex
            DescriptorType.CombinedImageSampler, // 3: u_BiomeTex
            DescriptorType.StorageBuffer,        // 4: InteractionHashTable
            DescriptorType.CombinedImageSampler, // 5: InteractionAtlas
            DescriptorType.UniformBuffer);       // 6: GrassCullParams

        ulong frameBladeBytes = (ulong)(MaxTotalBlades * Marshal.SizeOf<GpuGrassBlade>());
        ulong frameIndBytes = 2ul * (ulong)Marshal.SizeOf<DrawIndirectCmd>();

        var vk = _vulkan.Vk;
        var writes = stackalloc WriteDescriptorSet[7];
        for (uint f = 0; f < _framesInFlight; f++)
        {
            for (uint r = 0; r < 2; r++)
            {
                uint setIdx = f * 2u + r;
                DescriptorSet set = _compute.Sets[setIdx];

                DescriptorBufferInfo bInfo = new() { Buffer = _bladeSsbo.Handle, Offset = f * frameBladeBytes, Range = frameBladeBytes };
                DescriptorBufferInfo iInfo = new() { Buffer = _indirectBuf.Handle, Offset = f * frameIndBytes, Range = frameIndBytes };
                DescriptorImageInfo hInfo = new() { Sampler = _heightTex.Sampler, ImageView = _heightTex.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorImageInfo bioInfo = new() { Sampler = _biomeTex.Sampler, ImageView = _biomeTex.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorBufferInfo hashInfo = new() { Buffer = _interaction.HashTableSsbo.Handle, Offset = 0, Range = _interaction.HashTableSsbo.Size };
                DescriptorImageInfo atlasInfo = new() { Sampler = _interaction.AtlasTexture.Sampler, ImageView = _interaction.AtlasTexture.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorBufferInfo uInfo = new() { Buffer = (r == 0 ? _cullUboNear : _cullUboMid).Handle, Offset = f * uboSize, Range = uboSize };

                writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bInfo };
                writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &iInfo };
                writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &hInfo };
                writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &bioInfo };
                writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &hashInfo };
                writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &atlasInfo };
                writes[6] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &uInfo };
                vk.UpdateDescriptorSets(_vulkan.Device, 7, writes, 0, null);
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

    public void QueueSnapshotUpload(Vector4[] heights, byte[] biomes)
    {
        _pendingHeights = heights;
        _pendingBiomes = biomes;
        _pendingUpload = true;
    }

    public void StageFrame(in GrassCullUbo nearUbo, uint nearGrid, in GrassCullUbo midUbo, uint midGrid)
    {
        _stagedNear = nearUbo;
        _stagedNearGrid = nearGrid;
        _stagedMid = midUbo;
        _stagedMidGrid = midGrid;
        _cullStaged = true;
    }

    public void StageEmpty() => _cullStaged = false;

    /// <summary>Runs outside the G-buffer render pass (right after SurfaceInteractionPass.Record).</summary>
    public unsafe void RecordCompute(CommandBuffer cmd, uint frameIndex)
    {
        _cullRecordedThisFrame = false;
        uint f = frameIndex % _framesInFlight;

        // Read back the completed counts from this frame slot before resetting them (fence already waited!)
        var indSpan = _indirectBuf.GetMappedSpan<DrawIndirectCmd>();
        LastNearBladeCount = indSpan[(int)(f * 2u + 0u)].InstanceCount;
        LastMidBladeCount  = indSpan[(int)(f * 2u + 1u)].InstanceCount;

        // Upload new 128x128 curved-planet height + biome snapshot if ready
        if (_pendingUpload && _pendingHeights != null && _pendingBiomes != null)
        {
            _pendingUpload = false;
            _pendingHeights.AsSpan().CopyTo(_heightStaging.GetMappedSpan<Vector4>());
            _pendingBiomes.AsSpan().CopyTo(_biomeStaging.GetMappedSpan<byte>());

            var prevLayout = _texturesInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined;
            _texturesInitialized = true;

            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _heightTex.Image, prevLayout, ImageLayout.TransferDstOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _biomeTex.Image,  prevLayout, ImageLayout.TransferDstOptimal);

            BufferImageCopy region = new()
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageExtent = new Extent3D(SnapshotSize, SnapshotSize, 1)
            };
            _vulkan.Vk.CmdCopyBufferToImage(cmd, _heightStaging.Handle, _heightTex.Image, ImageLayout.TransferDstOptimal, 1, &region);
            _vulkan.Vk.CmdCopyBufferToImage(cmd, _biomeStaging.Handle,  _biomeTex.Image,  ImageLayout.TransferDstOptimal, 1, &region);

            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _heightTex.Image, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, _biomeTex.Image,  ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            _hasSnapshot = true;
        }

        if (!_hasSnapshot || !_cullStaged) return;

        // Reset indirect commands for this frame slot
        indSpan[(int)(f * 2u + 0u)] = new DrawIndirectCmd { VertexCount = NearVertexCount, InstanceCount = 0u, FirstVertex = 0u, FirstInstance = 0u };
        indSpan[(int)(f * 2u + 1u)] = new DrawIndirectCmd { VertexCount = MidVertexCount,  InstanceCount = 0u, FirstVertex = 0u, FirstInstance = (uint)MaxNearBlades };

        _cullUboNear.GetMappedSpan<GrassCullUbo>()[(int)f] = _stagedNear;
        _cullUboMid.GetMappedSpan<GrassCullUbo>()[(int)f]  = _stagedMid;

        Vector4 dummyPush = Vector4.Zero;
        uint nearGroups = (_stagedNearGrid + 15u) / 16u;
        uint midGroups  = (_stagedMidGrid + 15u) / 16u;

        _compute.Run(cmd, f * 2u + 0u, "Assets/Shaders/grass_cull.comp", dummyPush, nearGroups, nearGroups);
        _compute.Run(cmd, f * 2u + 1u, "Assets/Shaders/grass_cull.comp", dummyPush, midGroups,  midGroups);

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

    /// <summary>Draws all surviving Near + Mid opaque 3D Bezier blades in 2 vkCmdDrawIndirect calls inside the G-buffer pass.</summary>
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
        ulong baseOffset = f * 2ul * cmdSize;

        // Near LOD: 21-vert curved Bezier blades (0..21 m)
        var pushNear = new GrassPushConstants
        {
            ViewProj = viewFromEye,
            WindParams = new Vector4(timeSeconds, 0.24f, 0f, 0f),
            BaseColorA = new Vector4(0.048f, 0.108f, 0.024f, 1f),
            TipColorA  = new Vector4(0.142f, 0.215f, 0.048f, 1f)
        };
        vk.CmdPushConstants(cmd, pipe.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(GrassPushConstants), &pushNear);
        vk.CmdDrawIndirect(cmd, _indirectBuf.Handle, baseOffset, 1, (uint)cmdSize);

        // Mid LOD: 9-vert curved Bezier blades (20..54 m)
        var pushMid = pushNear;
        pushMid.WindParams.Z = 1f;
        vk.CmdPushConstants(cmd, pipe.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(GrassPushConstants), &pushMid);
        vk.CmdDrawIndirect(cmd, _indirectBuf.Handle, baseOffset + cmdSize, 1, (uint)cmdSize);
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
        _cullUboNear?.Dispose();
        _cullUboMid?.Dispose();
        _heightStaging?.Dispose();
        _biomeStaging?.Dispose();
        _heightTex?.Dispose();
        _biomeTex?.Dispose();
    }
}
