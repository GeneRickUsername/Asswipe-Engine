using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Data.Ground;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Manages the GPU CubeSphere Spatial-Hash Surface Interaction Field: a fixed 1024×1024 RGBA16F tile atlas
/// (16×16 = 256 LRU tiles of 64×64 texels, ~8 MB VRAM) indexed by a 1024-slot open-addressed spatial hash table.
/// Stamps 3D analytic capsules/spheres (feet, knees/hips/torso when crawling, wheels, dynamic bodies) via compute
/// shader so gaps, chassis clearance, and bridges work accurately, feeding permanent footprints into terrain.frag
/// and live/persistent trampling into the GPU Bezier grass pass.
/// </summary>
public sealed class SurfaceInteractionPass : EngineClass, IDisposable
{
    public const int HashCapacity = 1024;
    public const int HashMask = HashCapacity - 1;
    public const int AtlasGrid = 16;
    public const int MaxTiles = AtlasGrid * AtlasGrid; // 256 physical tiles
    public const int TilePx = 64;
    public const int AtlasPx = AtlasGrid * TilePx; // 1024x1024
    public const uint EmptyKey = 0xFFFFFFFFu;
    public const double TargetTileMeters = 4.0; // ~6.25 cm per texel for crisp footprints & limb silhouettes
    public const int MaxTileJobsPerFrame = 64;
    public const int MaxPrimitivesPerFrame = 512;

    public const string HashBufferResource = "InteractionHashSSBO";
    public const string AtlasTextureResource = "InteractionAtlasTex";

    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanTextureManager _textures = default!;

    [StructLayout(LayoutKind.Sequential)]
    public struct HashEntry
    {
        public uint PackedKey;
        public uint PlanetHash;
        public uint TileSlot;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GpuTileJob
    {
        public Vector4 Corner00;  // xyz = surface pos relative to frame anchor, w = slot
        public Vector4 Corner10;  // xyz = surface pos, w = clearFlag (1 = wipe tile)
        public Vector4 Corner01;  // xyz = surface pos, w = firstPrim
        public Vector4 Corner11;  // xyz = surface pos, w = primCount
        public Vector4 UpAndWidth;// xyz = surface unit up, w = tileWidthMeters
        public Vector4 TanU;      // xyz = +U unit tangent, w = elasticDecay
        public Vector4 TanV;      // xyz = +V unit tangent, w = 0
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GpuInteractionPrimitive
    {
        public Vector4 P0Radius;     // xyz = capsule A relative to frame anchor (planet space), w = radius
        public Vector4 P1Strength;   // xyz = capsule B relative to frame anchor (planet space), w = strength
        public Vector4 VelGroundGap; // xyz = linear velocity (planet space), w = max ground gap for footprints
        public Vector4 Weights;      // x = footprintWeight, y = grassWeight, z = grassMaxHeight, w = 0
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StampPush
    {
        public uint JobCount;
        public float Dt;
        public float Pad0;
        public float Pad1;
    }

    public readonly record struct TileKey(uint PlanetHash, uint Side, uint TileX, uint TileY);

    private sealed class SlotRecord
    {
        public TileKey Key;
        public bool Occupied;
        public int LastUsedFrame;
        public GpuTileJob LastGeometry;
    }

    public VulkanBuffer HashTableSsbo { get; private set; } = null!;
    public VulkanBuffer TileJobSsbo { get; private set; } = null!;
    public VulkanBuffer PrimitiveSsbo { get; private set; } = null!;
    public uint AtlasTextureId { get; private set; }
    public VulkanTextureAsset AtlasTexture { get; private set; } = null!;

    private ComputeProgram _compute = null!;
    private uint _framesInFlight = 2;
    private readonly SlotRecord[] _slots = new SlotRecord[MaxTiles];
    private readonly Dictionary<TileKey, int> _keyToSlot = new(MaxTiles);
    private readonly HashEntry[] _cpuHash = new HashEntry[HashCapacity];
    private bool _hashDirty = true;
    private bool _atlasCleared;
    private int _frame;

    private readonly List<GpuTileJob> _stagedJobs = new(MaxTileJobsPerFrame);
    private readonly List<GpuInteractionPrimitive> _stagedPrims = new(MaxPrimitivesPerFrame);
    private float _stagedDt;

    public int ActiveTileCount => _keyToSlot.Count;
    public int LastJobsDispatched { get; private set; }
    /// <summary>On-ground debug overlay (toggled with F9 or --debug-ground): 0 = Off, 1 = Interaction Field (footprints/wake/tiles), 2 = Terrain POM Heightmap.</summary>
    public uint DebugVisualizeMode { get; set; }

    public uint PackTilesAndDebug(PlanetGround ground)
        => (TilesPerSideFor(ground) & 0x0FFFFFFFu) | ((DebugVisualizeMode & 0xFu) << 28);

    public static uint TilesPerSideFor(PlanetGround ground)
    {
        double faceArc = ground.Radius * (Math.PI * 0.5);
        // 24-bit tile coords support up to 16.7M tiles/side -> exact 4 m footprint tiles even on a 1:1 Earth (R = 6,371 km)!
        int n = Math.Clamp((int)Math.Round(faceArc / TargetTileMeters), 16, 4_000_000);
        return (uint)n;
    }

    public static uint PlanetHashOf(int planetSeed)
    {
        uint x = (uint)planetSeed ^ 0x51F3A9C7u;
        x ^= x >> 16; x *= 0x7FEB352Du; x ^= x >> 15; x *= 0x846CA68Bu; x ^= x >> 16;
        return x == 0 ? 1u : x;
    }

    public static uint PackKeyLo(uint side, uint tx) => ((side & 7u) << 28) | (tx & 0x0FFFFFFFu);
    public static uint PackKeyHi(uint ty) => ty & 0x0FFFFFFFu;

    public static uint HashSlot(uint keyLo, uint keyHi, uint planetHash)
    {
        uint h = (keyLo ^ (keyHi * 0x85EBCA6Bu)) ^ (planetHash * 0x9E3779B9u);
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return h & HashMask;
    }

    public unsafe void Initialize(uint framesInFlight = 2)
    {
        _framesInFlight = Math.Max(1u, framesInFlight);
        for (int i = 0; i < MaxTiles; i++) _slots[i] = new SlotRecord();
        for (int i = 0; i < HashCapacity; i++) _cpuHash[i] = new HashEntry { PackedKey = EmptyKey };

        HashTableSsbo = _buffer.CreateBuffer(
            size: (ulong)(HashCapacity * Marshal.SizeOf<HashEntry>()),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        ulong jobSliceBytes = (ulong)(MaxTileJobsPerFrame * Marshal.SizeOf<GpuTileJob>());
        ulong primSliceBytes = (ulong)(MaxPrimitivesPerFrame * Marshal.SizeOf<GpuInteractionPrimitive>());

        TileJobSsbo = _buffer.CreateBuffer(
            size: _framesInFlight * jobSliceBytes,
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        PrimitiveSsbo = _buffer.CreateBuffer(
            size: _framesInFlight * primSliceBytes,
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        AtlasTexture = _textures.CreateStorageTexture(
            AtlasPx, AtlasPx,
            Format.R16G16B16A16Sfloat,
            Filter.Linear, Filter.Linear,
            SamplerMipmapMode.Nearest,
            SamplerAddressMode.ClampToEdge);
        AtlasTextureId = _textures.RegisterTexture(AtlasTextureResource, AtlasTexture);

        // One descriptor set per frame-in-flight so Frame N+1 never overwrites Frame N's in-flight jobs/primitives!
        _compute = new ComputeProgram(_vulkan, sets: _framesInFlight, pushSize: (uint)Marshal.SizeOf<StampPush>(),
            DescriptorType.StorageBuffer,
            DescriptorType.StorageBuffer,
            DescriptorType.StorageImage);

        var vk = _vulkan.Vk;
        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[3];
        for (uint f = 0; f < _framesInFlight; f++)
        {
            DescriptorSet set = _compute.Sets[f];
            DescriptorBufferInfo jobInfo = new() { Buffer = TileJobSsbo.Handle, Offset = f * jobSliceBytes, Range = jobSliceBytes };
            DescriptorBufferInfo primInfo = new() { Buffer = PrimitiveSsbo.Handle, Offset = f * primSliceBytes, Range = primSliceBytes };
            DescriptorImageInfo imgInfo = new() { ImageView = AtlasTexture.ImageView, ImageLayout = ImageLayout.General };
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &jobInfo };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &primInfo };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &imgInfo };
            vk.UpdateDescriptorSets(_vulkan.Device, 3, writes, 0, null);
        }

        UploadHashTable();
    }

    /// <summary>Allocates or touches an LRU physical tile slot in the 256-tile CubeSphere atlas.</summary>
    public int AcquireSlot(TileKey key, out bool needsClear)
    {
        if (_keyToSlot.TryGetValue(key, out int existing))
        {
            _slots[existing].LastUsedFrame = _frame;
            needsClear = false;
            return existing;
        }

        // Find first free slot, or evict least-recently-used slot
        int chosen = -1;
        int oldestFrame = int.MaxValue;
        for (int i = 0; i < MaxTiles; i++)
        {
            if (!_slots[i].Occupied) { chosen = i; break; }
            if (_slots[i].LastUsedFrame < oldestFrame) { oldestFrame = _slots[i].LastUsedFrame; chosen = i; }
        }

        if (_slots[chosen].Occupied)
            _keyToSlot.Remove(_slots[chosen].Key);

        _slots[chosen].Key = key;
        _slots[chosen].Occupied = true;
        _slots[chosen].LastUsedFrame = _frame;
        _keyToSlot[key] = chosen;
        _hashDirty = true;
        needsClear = true;
        return chosen;
    }

    public void BeginStage(float deltaTime)
    {
        _frame++;
        _stagedJobs.Clear();
        _stagedPrims.Clear();
        _stagedDt = Math.Clamp(deltaTime, 0.001f, 0.05f);
    }

    public void AddTileJob(in GpuTileJob job, ReadOnlySpan<GpuInteractionPrimitive> tilePrims)
    {
        if (_stagedJobs.Count >= MaxTileJobsPerFrame) return;
        int first = _stagedPrims.Count;
        int count = Math.Min(tilePrims.Length, MaxPrimitivesPerFrame - first);
        for (int i = 0; i < count; i++) _stagedPrims.Add(tilePrims[i]);

        var j = job;
        j.Corner01.W = first;
        j.Corner11.W = count;
        _stagedJobs.Add(j);

        int slot = (int)MathF.Round(j.Corner00.W);
        if (slot >= 0 && slot < MaxTiles)
            _slots[slot].LastGeometry = j;
    }

    /// <summary>Runs the compute stamp pass before GrassPass and the G-buffer pass, leaving the atlas in ShaderReadOnlyOptimal.</summary>
    public unsafe void Record(CommandBuffer cmd, uint frameIndex = 0)
    {
        if (_hashDirty) UploadHashTable();

        // First frame: clear the entire 1024x1024 atlas to 0 cleanly
        if (!_atlasCleared)
        {
            _atlasCleared = true;
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, AtlasTexture.Image, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
            ClearColorValue zero = new(0f, 0f, 0f, 0f);
            ImageSubresourceRange range = new(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            _vulkan.Vk.CmdClearColorImage(cmd, AtlasTexture.Image, ImageLayout.TransferDstOptimal, &zero, 1, &range);
            VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, AtlasTexture.Image, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
        }

        LastJobsDispatched = _stagedJobs.Count;
        if (_stagedJobs.Count == 0) return;

        uint f = frameIndex % _framesInFlight;
        // Upload staged jobs & primitives into this frame-in-flight's dedicated slice (fence already waited!)
        var dstJobs = TileJobSsbo.GetMappedSpan<GpuTileJob>().Slice((int)(f * MaxTileJobsPerFrame), MaxTileJobsPerFrame);
        for (int i = 0; i < _stagedJobs.Count; i++) dstJobs[i] = _stagedJobs[i];
        var dstPrims = PrimitiveSsbo.GetMappedSpan<GpuInteractionPrimitive>().Slice((int)(f * MaxPrimitivesPerFrame), MaxPrimitivesPerFrame);
        for (int i = 0; i < _stagedPrims.Count; i++) dstPrims[i] = _stagedPrims[i];

        VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, AtlasTexture.Image, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.General);

        var push = new StampPush { JobCount = (uint)_stagedJobs.Count, Dt = _stagedDt };
        // Dispatch (8x8xJobCount) workgroups covering 64x64 texels per active tile
        _compute.Run(cmd, f, "Assets/Shaders/interaction_stamp.comp", push, 8u, 8u, (uint)_stagedJobs.Count);

        VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, AtlasTexture.Image, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void UploadHashTable()
    {
        _hashDirty = false;
        for (int i = 0; i < HashCapacity; i++)
            _cpuHash[i] = new HashEntry { PackedKey = EmptyKey };

        foreach (var (key, slot) in _keyToSlot)
        {
            uint keyLo = PackKeyLo(key.Side, key.TileX);
            uint keyHi = PackKeyHi(key.TileY);
            uint idx = HashSlot(keyLo, keyHi, key.PlanetHash);
            for (uint probe = 0; probe < 12; probe++)
            {
                uint at = (idx + probe) & HashMask;
                if (_cpuHash[at].PackedKey == EmptyKey)
                {
                    _cpuHash[at] = new HashEntry { PackedKey = keyLo, PlanetHash = key.PlanetHash, TileSlot = (uint)slot, Flags = keyHi };
                    break;
                }
            }
        }

        _cpuHash.AsSpan().CopyTo(HashTableSsbo.GetMappedSpan<HashEntry>());
    }

    public void Dispose()
    {
        _compute?.Dispose();
        HashTableSsbo?.Dispose();
        TileJobSsbo?.Dispose();
        PrimitiveSsbo?.Dispose();
    }
}
