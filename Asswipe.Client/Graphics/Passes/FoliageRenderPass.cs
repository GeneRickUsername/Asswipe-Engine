using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Foliage;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Graphics.Passes;

[StructLayout(LayoutKind.Sequential)]
public struct GpuFoliageInstance
{
    public Vector4 PosScale;   // xyz = position relative to camera (m), w = uniform scale (LOD0) or billboard radius (impostor)
    public Vector4 Rotation;   // xyzw = unit quaternion
    public Vector4 TintPhase;  // rgb = biome/instance tint, a = wind phase (rad)
    public Vector4 FadeParams; // x = fade [0..1], y = fadePolarity (0=fadeOut, 1=fadeIn), z = distance (m), w = windShelter [0..1]
}

/// <summary>Per-candidate culling metadata consumed by <c>foliage_cull.comp</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuFoliageCullMeta
{
    public Vector4 CenterRadius; // xyz = bounds center relative to current eye (m), w = cull radius (m)
    public uint DstBase;         // base offset inside this frame's compacted InstanceSsbo region
    public uint BatchIndex;      // index into BatchCmdMap
    public uint IsImpostor;      // 0 = LOD0 3D, 1 = Impostor
    public uint Pad;
}

/// <summary>
/// Alan Wake 2–style GPU-driven Hi-Z occlusion-culled, indirect-drawn planetary foliage &amp; auto-baked hemi-octahedral impostor pass.
/// <list type="number">
/// <item><see cref="BuildHiZ"/> downsamples the reversed-Z G-buffer depth into a conservative min-depth Hi-Z pyramid (<c>hiz_build.comp</c>).</item>
/// <item><see cref="RecordCompute"/> tests every candidate tree/bush/impostor sphere against the previous frame's Hi-Z pyramid (<c>foliage_cull.comp</c>),
/// compacting survivors into <see cref="InstanceSsbo"/> and populating <c>VkDrawIndexedIndirectCommand</c> / <c>VkDrawIndirectCommand</c> counts.</item>
/// <item><see cref="Record"/> draws surviving LOD0 submeshes via <c>vkCmdDrawIndexedIndirect</c> and impostors via <c>vkCmdDrawIndirect</c>
/// (with automatic direct fallback on frame 0 / resize / teleport).</item>
/// </list>
/// </summary>
public sealed class FoliageRenderPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private VulkanTextureManager _textures = default!;

    public const string SolidPipelineId = "foliage_solid";
    public const string LeavesPipelineId = "foliage_leaves";
    public const string ImpostorPipelineId = "foliage_impostor";
    public const string DescriptorLayoutId = "foliage";

    public const int MaxInstancesPerFrame = 65536;
    private const int MaxCullBatches = 128;
    private const int MaxIndirectCommands = 512;
    private const uint IndirectStrideUints = 5u; // 20 bytes = sizeof(VkDrawIndexedIndirectCommand)
    private const uint MaxDescriptorSets = 512;
    private const int MaxHiZMips = 10;

    [StructLayout(LayoutKind.Sequential)]
    private struct FoliagePushConstants
    {
        public Matrix4x4 ViewProj;
        public Vector4 WindTime;   // x = time, y = windStrength, z = windFlutter, w = alphaCutoff
        public Vector4 MatParams;  // x = roughness, y = materialId/255, z = flags, w = pomDepth
        public Vector4 TintCurv;   // rgb = tint, w = silhouetteCurvature
        public Vector4 ActorPush;  // xyz = actor/player pos relative to camera (m), w = push radius (m)
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ImpostorPushConstants
    {
        public Matrix4x4 ViewProj;
        public Vector4 GridParams; // x = gridSize, y = materialId/255, z = roughness, w = alphaCutoff
        public Vector4 WindTime;   // x = time, y = windStrength, z = sss, w = specular
        public Vector4 TintExtra;  // rgb = tint, w = 0
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct GpuBatchCmdMap
    {
        public fixed uint Slots[8];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FoliageCullPushConstants
    {
        public Matrix4x4 PrevViewProj;
        public Vector4 EyeDeltaEnable; // xyz = curEye - prevEye, w = 1 if Hi-Z valid else 0
        public Vector4 HiZParams;      // x = hizW, y = hizH, z = maxMip, w = candidateCount
        public Vector4 Extra;          // x = regionInstanceBase, y = strideUints (5), z = 0, w = 0
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HiZPushConstants
    {
        public int SrcW, SrcH, DstW, DstH;
    }

    public readonly record struct Batch(FoliageModelAsset Model, int FirstInstance, int Count);

    public VulkanBuffer InstanceSsbo { get; private set; } = null!;
    public uint FrameRegionCount { get; private set; } = 1;

    /// <summary>Optional actor push-through deflection in camera-relative coordinates (xyz = offset from camera, w = radius m; 0 = off).</summary>
    public Vector4 ActorPushRelCam { get; set; }

    /// <summary>Toggle for GPU Hi-Z occlusion culling (default true).</summary>
    public bool HiZCullingEnabled { get; set; } = true;

    /// <summary>Stats from the most recent <see cref="Record"/> call.</summary>
    public int Lod0Drawn { get; private set; }
    public int ImpostorsDrawn { get; private set; }
    public bool UsedGpuIndirect { get; private set; }

    private DescriptorPool _pool;
    private bool _missingPipelineWarned;
    private readonly Queue<(DescriptorSet Set, long Until)> _released = new();
    private long _recorded;

    // GPU-driven Hi-Z + Indirect culling resources
    private VulkanBuffer _candidateSsbo = null!;
    private VulkanBuffer _metaSsbo = null!;
    private VulkanBuffer _batchMapSsbo = null!;
    private VulkanBuffer _indirectBuf = null!;
    private ComputeProgram _cullProg = null!;
    private ComputeProgram _hizProg = null!;

    private Image _hizImage;
    private DeviceMemory _hizMemory;
    private ImageView _hizFullView;
    private ImageView[] _hizMipViews = Array.Empty<ImageView>();
    private Sampler _hizSampler;
    private int _hizWidth, _hizHeight, _hizMipCount;
    private ulong _hizTargetVersion;
    private bool _hizValid;
    private bool _prevMapEditorView;
    private Vector3D<double> _prevEye;
    private Matrix4x4 _prevViewProj;

    private bool _gpuIndirectReadyThisFrame;
    private readonly List<(int SubmeshCmdBase, int SubmeshCount)> _lod0CmdMap = new(32);
    private readonly List<int> _impCmdMap = new(32);

    private GpuFoliageInstance[] _staged = Array.Empty<GpuFoliageInstance>();
    private GpuFoliageCullMeta[] _stagedMeta = Array.Empty<GpuFoliageCullMeta>();
    private int _stagedCount;
    private readonly List<Batch> _lod0Batches = new(16);
    private readonly List<Batch> _impostorBatches = new(16);

    public int RegionBase(uint frameIndex) => (int)(frameIndex % FrameRegionCount) * MaxInstancesPerFrame;

    public unsafe void Initialize(uint framesInFlight = 2)
    {
        FrameRegionCount = Math.Max(1u, framesInFlight);
        ulong instRegionBytes = (ulong)(MaxInstancesPerFrame * Marshal.SizeOf<GpuFoliageInstance>());
        ulong metaRegionBytes = (ulong)(MaxInstancesPerFrame * Marshal.SizeOf<GpuFoliageCullMeta>());
        ulong mapRegionBytes = (ulong)(MaxCullBatches * sizeof(GpuBatchCmdMap));
        ulong indRegionBytes = (ulong)(MaxIndirectCommands * IndirectStrideUints * sizeof(uint));

        InstanceSsbo = _buffer.CreateBuffer(
            size: FrameRegionCount * instRegionBytes,
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        _candidateSsbo = _buffer.CreateBuffer(
            size: FrameRegionCount * instRegionBytes,
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        _metaSsbo = _buffer.CreateBuffer(
            size: FrameRegionCount * metaRegionBytes,
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        _batchMapSsbo = _buffer.CreateBuffer(
            size: FrameRegionCount * mapRegionBytes,
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        _indirectBuf = _buffer.CreateBuffer(
            size: FrameRegionCount * indRegionBytes,
            usage: BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        var sizes = stackalloc DescriptorPoolSize[2];
        sizes[0] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = MaxDescriptorSets };
        sizes[1] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = MaxDescriptorSets * 2 };

        DescriptorPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit,
            MaxSets = MaxDescriptorSets,
            PoolSizeCount = 2,
            PPoolSizes = sizes
        };
        if (_vulkan.Vk.CreateDescriptorPool(_vulkan.Device, &poolInfo, null, out _pool) != Result.Success)
            throw new Exception("[FoliageRenderPass] Failed to create descriptor pool.");

        // Initialize compute pipelines for Hi-Z pyramid & indirect foliage culling
        _cullProg = new ComputeProgram(
            _vulkan,
            FrameRegionCount,
            (uint)sizeof(FoliageCullPushConstants),
            DescriptorType.StorageBuffer,        // 0: CandidateInstances
            DescriptorType.StorageBuffer,        // 1: CandidateMeta
            DescriptorType.StorageBuffer,        // 2: BatchCmdMap
            DescriptorType.StorageBuffer,        // 3: CulledInstances (InstanceSsbo)
            DescriptorType.StorageBuffer,        // 4: IndirectCommands
            DescriptorType.CombinedImageSampler  // 5: u_HiZ
        );
        _cullProg.Load("Assets/Shaders/foliage_cull.comp");

        for (uint f = 0; f < FrameRegionCount; f++)
        {
            BindRange(_cullProg.Sets[f], 0, _candidateSsbo.Handle, f * instRegionBytes, instRegionBytes);
            BindRange(_cullProg.Sets[f], 1, _metaSsbo.Handle, f * metaRegionBytes, metaRegionBytes);
            BindRange(_cullProg.Sets[f], 2, _batchMapSsbo.Handle, f * mapRegionBytes, mapRegionBytes);
            BindRange(_cullProg.Sets[f], 3, InstanceSsbo.Handle, 0, Vk.WholeSize);
            BindRange(_cullProg.Sets[f], 4, _indirectBuf.Handle, f * indRegionBytes, indRegionBytes);
        }

        _hizProg = new ComputeProgram(
            _vulkan,
            MaxHiZMips,
            (uint)sizeof(HiZPushConstants),
            DescriptorType.CombinedImageSampler, // 0: u_SrcDepth
            DescriptorType.StorageImage          // 1: u_DstMip
        );
        _hizProg.Load("Assets/Shaders/hiz_build.comp");

        SamplerCreateInfo hizSamp = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Nearest,
            MinFilter = Filter.Nearest,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MinLod = 0f,
            MaxLod = MaxHiZMips
        };
        if (_vulkan.Vk.CreateSampler(_vulkan.Device, &hizSamp, null, out _hizSampler) != Result.Success)
            throw new Exception("[FoliageRenderPass] Failed to create Hi-Z sampler.");
    }

    private unsafe void BindRange(DescriptorSet set, uint binding, Buffer buffer, ulong offset, ulong range)
    {
        DescriptorBufferInfo info = new() { Buffer = buffer, Offset = offset, Range = range };
        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &info
        };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
    }

    /// <summary>Stages this frame's LOD0 and Impostor batches (with per-instance culling bounds for <see cref="RecordCompute"/>).</summary>
    public void Stage(
        GpuFoliageInstance[] instances,
        GpuFoliageCullMeta[] meta,
        int count,
        IReadOnlyList<Batch> lod0Batches,
        IReadOnlyList<Batch> impostorBatches)
    {
        _staged = instances;
        _stagedMeta = meta;
        _stagedCount = Math.Min(count, Math.Min(instances.Length, MaxInstancesPerFrame));
        _lod0Batches.Clear();
        for (int i = 0; i < lod0Batches.Count; i++) _lod0Batches.Add(lod0Batches[i]);
        _impostorBatches.Clear();
        for (int i = 0; i < impostorBatches.Count; i++) _impostorBatches.Add(impostorBatches[i]);
    }

    /// <summary>Backward-compatible overload when caller does not supply Hi-Z sphere metadata.</summary>
    public void Stage(GpuFoliageInstance[] instances, int count, IReadOnlyList<Batch> lod0Batches, IReadOnlyList<Batch> impostorBatches)
        => Stage(instances, Array.Empty<GpuFoliageCullMeta>(), count, lod0Batches, impostorBatches);

    /// <summary>Gives back the descriptor sets of a model that isn't staged any more, once no frame on its way uses them.</summary>
    public void Release(FoliageModelAsset model)
    {
        foreach (var part in model.Submeshes)
        {
            Later(part.DescriptorSet);
            part.DescriptorSet = default;
        }
        Later(model.ImpostorDescriptorSet);
        model.ImpostorDescriptorSet = default;

        void Later(DescriptorSet set)
        {
            if (set.Handle != 0) _released.Enqueue((set, _recorded + FrameRegionCount + 1));
        }
    }

    private unsafe void FreeReleased()
    {
        _recorded++;
        while (_released.TryPeek(out var old) && old.Until <= _recorded)
        {
            var set = _released.Dequeue().Set;
            _vulkan.Vk.FreeDescriptorSets(_vulkan.Device, _pool, 1, &set);
        }
    }

    /// <summary>
    /// Runs BEFORE the G-buffer rendering pass: uploads staged foliage candidates, initializes indirect draw buffers,
    /// and dispatches <c>foliage_cull.comp</c> against the previous frame's Hi-Z min-depth pyramid!
    /// </summary>
    public unsafe void RecordCompute(CommandBuffer cmd, uint frameIndex, in Vector3D<double> eye, bool mapEditorView)
    {
        _gpuIndirectReadyThisFrame = false;
        _lod0CmdMap.Clear();
        _impCmdMap.Clear();

        if (!HiZCullingEnabled || _stagedCount <= 0 || _stagedMeta.Length < _stagedCount || _hizFullView.Handle == 0)
            return;

        int totalBatches = _lod0Batches.Count + _impostorBatches.Count;
        if (totalBatches == 0 || totalBatches > MaxCullBatches) return;

        uint slot = frameIndex % FrameRegionCount;
        int regionBase = (int)slot * MaxInstancesPerFrame;
        int mapBase = (int)slot * MaxCullBatches;
        int indBase = (int)slot * MaxIndirectCommands * (int)IndirectStrideUints;

        // 1. Pre-populate VkDrawIndexedIndirectCommand (LOD0 submeshes) & VkDrawIndirectCommand (Impostors) with instanceCount = 0
        var indSpan = _indirectBuf.GetMappedSpan<uint>();
        var mapSpan = _batchMapSsbo.GetMappedSpan<GpuBatchCmdMap>();
        int cmdCursor = 0;
        int batchIdx = 0;

        for (int b = 0; b < _lod0Batches.Count; b++)
        {
            var batch = _lod0Batches[b];
            var model = batch.Model;
            int subCount = Math.Min(model.Submeshes.Length, 8);
            if (cmdCursor + subCount > MaxIndirectCommands) return;

            GpuBatchCmdMap map = default;
            for (int k = 0; k < 8; k++) map.Slots[k] = 0xFFFFFFFFu;
            int firstCmd = cmdCursor;
            uint firstInst = (uint)(regionBase + batch.FirstInstance);

            for (int s = 0; s < subCount; s++)
            {
                var mesh = _meshes.GetMesh(model.Submeshes[s].MeshId);
                uint indexCount = mesh?.IndexCount ?? 0u;
                int off = indBase + cmdCursor * (int)IndirectStrideUints;
                indSpan[off + 0] = indexCount;
                indSpan[off + 1] = 0u; // GPU atomicAdd fills surviving instanceCount!
                indSpan[off + 2] = 0u; // firstIndex
                indSpan[off + 3] = 0u; // vertexOffset
                indSpan[off + 4] = firstInst;
                map.Slots[s] = (uint)cmdCursor;
                cmdCursor++;
            }

            mapSpan[mapBase + batchIdx] = map;
            _lod0CmdMap.Add((firstCmd, subCount));
            batchIdx++;
        }

        for (int b = 0; b < _impostorBatches.Count; b++)
        {
            var batch = _impostorBatches[b];
            if (cmdCursor + 1 > MaxIndirectCommands) return;

            GpuBatchCmdMap map = default;
            for (int k = 0; k < 8; k++) map.Slots[k] = 0xFFFFFFFFu;
            int off = indBase + cmdCursor * (int)IndirectStrideUints;
            // VkDrawIndirectCommand: vertexCount=6, instanceCount=0, firstVertex=0, firstInstance
            indSpan[off + 0] = 6u;
            indSpan[off + 1] = 0u;
            indSpan[off + 2] = 0u;
            indSpan[off + 3] = (uint)(regionBase + batch.FirstInstance);
            indSpan[off + 4] = 0u;
            map.Slots[0] = (uint)cmdCursor;
            mapSpan[mapBase + batchIdx] = map;
            _impCmdMap.Add(cmdCursor);
            cmdCursor++;
            batchIdx++;
        }

        // 2. Upload staged candidates & sphere metadata to this frame's region
        _staged.AsSpan(0, _stagedCount).CopyTo(_candidateSsbo.GetMappedSpan<GpuFoliageInstance>().Slice(regionBase, _stagedCount));
        _stagedMeta.AsSpan(0, _stagedCount).CopyTo(_metaSsbo.GetMappedSpan<GpuFoliageCullMeta>().Slice(regionBase, _stagedCount));

        // 3. Reprojection validity check (auto-disables Hi-Z cull on frame 1, teleport > 25 m, or MapEditor switch -> zero popping!)
        Vector3D<double> eyeDeltaD = eye - _prevEye;
        bool hizOk = _hizValid && !mapEditorView && !_prevMapEditorView && eyeDeltaD.LengthSquared < 625.0;

        var push = new FoliageCullPushConstants
        {
            PrevViewProj = _prevViewProj,
            EyeDeltaEnable = new Vector4((float)eyeDeltaD.X, (float)eyeDeltaD.Y, (float)eyeDeltaD.Z, hizOk ? 1f : 0f),
            HiZParams = new Vector4(_hizWidth, _hizHeight, MathF.Max(0f, _hizMipCount - 1), _stagedCount),
            Extra = new Vector4(regionBase, IndirectStrideUints, 0f, 0f)
        };

        uint groups = ((uint)_stagedCount + 63u) / 64u;
        _cullProg.Run(cmd, slot, "Assets/Shaders/foliage_cull.comp", push, groups, 1u, 1u);

        // Barrier: Compute shader writes to InstanceSsbo & IndirectBuf -> DrawIndirect & VertexShader reads
        MemoryBarrier barrier = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderWriteBit,
            DstAccessMask = AccessFlags.IndirectCommandReadBit | AccessFlags.ShaderReadBit
        };
        _vulkan.Vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.ComputeShaderBit,
            PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.VertexShaderBit,
            0, 1, &barrier, 0, null, 0, null);

        _gpuIndirectReadyThisFrame = true;
    }

    /// <summary>
    /// Runs right AFTER the G-buffer depth target transitions to <c>ShaderReadOnlyOptimal</c>:
    /// builds the reversed-Z min-depth Hi-Z mip pyramid for next frame's <see cref="RecordCompute"/>!
    /// </summary>
    public unsafe void BuildHiZ(CommandBuffer cmd, DeferredRenderPass deferred, in Vector3D<double> eye, in Matrix4x4 viewProj, bool mapEditorView)
    {
        if (!HiZCullingEnabled || deferred.DepthTarget == null) return;
        EnsureHiZPyramid(deferred);
        if (_hizImage.Handle == 0 || _hizMipCount <= 0) return;

        var vk = _vulkan.Vk;
        int fullW = (int)deferred.DepthTarget.Extent.Width;
        int fullH = (int)deferred.DepthTarget.Extent.Height;

        // Transition all Hi-Z mips -> General for compute writes
        ImageMemoryBarrier toGeneral = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = ImageLayout.Undefined,
            NewLayout = ImageLayout.General,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _hizImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, (uint)_hizMipCount, 0, 1),
            SrcAccessMask = AccessFlags.ShaderReadBit,
            DstAccessMask = AccessFlags.ShaderWriteBit
        };
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit, 0, 0, null, 0, null, 1, &toGeneral);

        int srcW = fullW, srcH = fullH;
        int dstW = _hizWidth, dstH = _hizHeight;

        for (int m = 0; m < _hizMipCount; m++)
        {
            var push = new HiZPushConstants { SrcW = srcW, SrcH = srcH, DstW = dstW, DstH = dstH };
            _hizProg.Run(cmd, (uint)m, "Assets/Shaders/hiz_build.comp", push, (uint)((dstW + 7) / 8), (uint)((dstH + 7) / 8), 1u);

            // Transition mip `m` General -> ShaderReadOnlyOptimal so mip `m+1` (and next frame's cull pass) can sample it
            ImageMemoryBarrier mipDone = new()
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _hizImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, (uint)m, 1, 0, 1),
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit
            };
            vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit, 0, 0, null, 0, null, 1, &mipDone);

            srcW = dstW;
            srcH = dstH;
            dstW = Math.Max(1, dstW >> 1);
            dstH = Math.Max(1, dstH >> 1);
        }

        _prevEye = eye;
        _prevViewProj = viewProj;
        _prevMapEditorView = mapEditorView;
        _hizValid = true;
    }

    private unsafe void EnsureHiZPyramid(DeferredRenderPass deferred)
    {
        if (_hizImage.Handle != 0 && _hizTargetVersion == deferred.TargetsVersion) return;

        DestroyHiZ();
        _hizTargetVersion = deferred.TargetsVersion;
        _hizValid = false;

        int fullW = Math.Max(2, (int)deferred.DepthTarget.Extent.Width);
        int fullH = Math.Max(2, (int)deferred.DepthTarget.Extent.Height);
        _hizWidth = Math.Max(1, fullW >> 1);
        _hizHeight = Math.Max(1, fullH >> 1);
        int mips = 1;
        for (int w = _hizWidth, h = _hizHeight; (w > 1 || h > 1) && mips < MaxHiZMips; w = Math.Max(1, w >> 1), h = Math.Max(1, h >> 1))
            mips++;
        _hizMipCount = mips;

        var vk = _vulkan.Vk;
        ImageCreateInfo imgInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.R32Sfloat,
            Extent = new Extent3D((uint)_hizWidth, (uint)_hizHeight, 1),
            MipLevels = (uint)_hizMipCount,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };
        if (vk.CreateImage(_vulkan.Device, &imgInfo, null, out _hizImage) != Result.Success)
            throw new Exception("[FoliageRenderPass] Failed to create Hi-Z pyramid image.");

        vk.GetImageMemoryRequirements(_vulkan.Device, _hizImage, out var memReq);
        MemoryAllocateInfo alloc = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = _buffer.FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        if (vk.AllocateMemory(_vulkan.Device, &alloc, null, out _hizMemory) != Result.Success)
            throw new Exception("[FoliageRenderPass] Failed to allocate Hi-Z pyramid memory.");
        vk.BindImageMemory(_vulkan.Device, _hizImage, _hizMemory, 0);

        ImageViewCreateInfo fullViewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _hizImage,
            ViewType = ImageViewType.Type2D,
            Format = Format.R32Sfloat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, (uint)_hizMipCount, 0, 1)
        };
        if (vk.CreateImageView(_vulkan.Device, &fullViewInfo, null, out _hizFullView) != Result.Success)
            throw new Exception("[FoliageRenderPass] Failed to create Hi-Z full view.");

        _hizMipViews = new ImageView[_hizMipCount];
        for (int m = 0; m < _hizMipCount; m++)
        {
            ImageViewCreateInfo mv = fullViewInfo with
            {
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, (uint)m, 1, 0, 1)
            };
            if (vk.CreateImageView(_vulkan.Device, &mv, null, out _hizMipViews[m]) != Result.Success)
                throw new Exception($"[FoliageRenderPass] Failed to create Hi-Z mip {m} view.");

            // Bind Hi-Z build descriptor set `m`: src = DepthTarget (m==0) or mip m-1; dst = mip m
            if (m == 0)
                _hizProg.Bind(0, 0, deferred.DepthTarget.ImageView, deferred.GBufferSampler, ImageLayout.ShaderReadOnlyOptimal);
            else
                _hizProg.Bind((uint)m, 0, _hizMipViews[m - 1], _hizSampler, ImageLayout.ShaderReadOnlyOptimal);
            _hizProg.Bind((uint)m, 1, _hizMipViews[m], default, ImageLayout.General);
        }

        // Bind full Hi-Z pyramid to all foliage_cull descriptor sets
        _cullProg.Bind(5, _hizFullView, _hizSampler, ImageLayout.ShaderReadOnlyOptimal);
    }

    private unsafe void DestroyHiZ()
    {
        var vk = _vulkan.Vk;
        foreach (var v in _hizMipViews)
            if (v.Handle != 0) vk.DestroyImageView(_vulkan.Device, v, null);
        _hizMipViews = Array.Empty<ImageView>();
        if (_hizFullView.Handle != 0) { vk.DestroyImageView(_vulkan.Device, _hizFullView, null); _hizFullView = default; }
        if (_hizImage.Handle != 0) { vk.DestroyImage(_vulkan.Device, _hizImage, null); _hizImage = default; }
        if (_hizMemory.Handle != 0) { vk.FreeMemory(_vulkan.Device, _hizMemory, null); _hizMemory = default; }
    }

    public unsafe void Record(CommandBuffer cmd, uint frameIndex, Matrix4x4 viewFromEye, float timeSeconds)
    {
        Lod0Drawn = 0;
        ImpostorsDrawn = 0;
        FreeReleased();
        if (_stagedCount <= 0)
        {
            UsedGpuIndirect = false;
            return;
        }

        uint slot = frameIndex % FrameRegionCount;
        int regionBase = (int)slot * MaxInstancesPerFrame;
        ulong indRegionByteBase = slot * (ulong)(MaxIndirectCommands * IndirectStrideUints * sizeof(uint));
        ulong indStrideBytes = IndirectStrideUints * sizeof(uint);

        bool useIndirect = _gpuIndirectReadyThisFrame;
        UsedGpuIndirect = useIndirect;
        if (!useIndirect)
        {
            // Direct fallback on frame 0 / resize / non-compute callers
            _staged.AsSpan(0, _stagedCount).CopyTo(InstanceSsbo.GetMappedSpan<GpuFoliageInstance>().Slice(regionBase, _stagedCount));
        }

        var vk = _vulkan.Vk;

        // 1. LOD0 3D multi-material instanced draws (bark + alpha-cutout leaf cards + SPOM rocks)
        if (_lod0Batches.Count > 0)
        {
            bool hasSolid = _pipeline.TryGetPipeline(SolidPipelineId, out var solidPipe);
            bool hasLeaves = _pipeline.TryGetPipeline(LeavesPipelineId, out var leavesPipe);
            if (!hasSolid || !hasLeaves)
            {
                if (!_missingPipelineWarned)
                {
                    _missingPipelineWarned = true;
                    LogWarning("[FoliageRenderPass] Foliage pipelines not compiled yet; skipping foliage draw.");
                }
                return;
            }

            for (int b = 0; b < _lod0Batches.Count; b++)
            {
                var batch = _lod0Batches[b];
                if (batch.Count <= 0 || batch.FirstInstance + batch.Count > _stagedCount) continue;

                var model = batch.Model;
                var sp = model.Species;
                uint firstInst = (uint)(regionBase + batch.FirstInstance);
                uint instCount = (uint)batch.Count;
                bool batchIndirect = useIndirect && b < _lod0CmdMap.Count;
                int cmdBase = batchIndirect ? _lod0CmdMap[b].SubmeshCmdBase : 0;
                int cmdSubCount = batchIndirect ? _lod0CmdMap[b].SubmeshCount : 0;

                for (int s = 0; s < model.Submeshes.Length; s++)
                {
                    var sm = model.Submeshes[s];
                    var mesh = _meshes.GetMesh(sm.MeshId);
                    if (mesh == null) continue;

                    EnsureSubmeshDescriptor(sm);
                    if (sm.DescriptorSet.Handle == 0) continue;

                    var pipe = sm.DoubleSided ? leavesPipe : solidPipe;
                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipe.Pipeline);

                    DescriptorSet set = sm.DescriptorSet;
                    vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipe.PipelineLayout, 0, 1, &set, 0, null);

                    uint flags = (sm.IsLeafCard ? 1u : 0u)
                               | (sm.HasNormalMap ? 2u : 0u)
                               | (sm.HasHeightMap ? 4u : 0u)
                               | (sp.SilhouettePom && sm.HasHeightMap && !sm.IsLeafCard ? 8u : 0u);

                    var push = new FoliagePushConstants
                    {
                        ViewProj = viewFromEye,
                        WindTime = new Vector4(timeSeconds, sp.WindStrength, sp.WindFlutter, sm.AlphaCutoff),
                        MatParams = new Vector4(sm.Roughness, sm.MaterialId / 255f, flags, sm.HasHeightMap ? sp.PomDepth : 0f),
                        TintCurv = new Vector4(sm.Tint.X, sm.Tint.Y, sm.Tint.Z, sp.SilhouetteCurvature),
                        ActorPush = ActorPushRelCam
                    };
                    vk.CmdPushConstants(cmd, pipe.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(FoliagePushConstants), &push);

                    Buffer vb = mesh.VertexBuffer;
                    ulong offset = 0;
                    vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &offset);
                    vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);

                    if (batchIndirect && s < cmdSubCount)
                        vk.CmdDrawIndexedIndirect(cmd, _indirectBuf.Handle, indRegionByteBase + (ulong)(cmdBase + s) * indStrideBytes, 1u, (uint)indStrideBytes);
                    else
                        vk.CmdDrawIndexed(cmd, mesh.IndexCount, instCount, 0, 0, firstInst);
                }

                Lod0Drawn += batch.Count;
            }
        }

        // 2. Auto-baked 8×8 hemi-octahedral impostor billboards (mid-to-far distance)
        if (_impostorBatches.Count > 0 && _pipeline.TryGetPipeline(ImpostorPipelineId, out var impPipe))
        {
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, impPipe.Pipeline);
            for (int b = 0; b < _impostorBatches.Count; b++)
            {
                var batch = _impostorBatches[b];
                if (batch.Count <= 0 || batch.FirstInstance + batch.Count > _stagedCount) continue;

                var model = batch.Model;
                if (model.ImpostorAlbedoTexId == 0 || model.ImpostorNormalDepthTexId == 0) continue;
                EnsureImpostorDescriptor(model);
                if (model.ImpostorDescriptorSet.Handle == 0) continue;

                var sp = model.Species;
                bool isRock = sp.Category == Asswipe.Shared.Prototypes.Nature.FoliageCategory.Rock;

                DescriptorSet set = model.ImpostorDescriptorSet;
                vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, impPipe.PipelineLayout, 0, 1, &set, 0, null);

                var push = new ImpostorPushConstants
                {
                    ViewProj = viewFromEye,
                    GridParams = new Vector4(model.ImpostorGridSize, (isRock ? sp.SolidMaterialId : sp.LeafMaterialId) / 255f, isRock ? 0.88f : 0.84f, 0.38f),
                    WindTime = new Vector4(timeSeconds, sp.WindStrength, isRock ? 0f : 0.55f, isRock ? 0.35f : 0.20f),
                    TintExtra = new Vector4(1f, 1f, 1f, 0f)
                };
                vk.CmdPushConstants(cmd, impPipe.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(ImpostorPushConstants), &push);

                if (useIndirect && b < _impCmdMap.Count)
                    vk.CmdDrawIndirect(cmd, _indirectBuf.Handle, indRegionByteBase + (ulong)_impCmdMap[b] * indStrideBytes, 1u, (uint)indStrideBytes);
                else
                    vk.CmdDraw(cmd, 6, (uint)batch.Count, 0, (uint)(regionBase + batch.FirstInstance));

                ImpostorsDrawn += batch.Count;
            }
        }
    }

    private void EnsureSubmeshDescriptor(FoliageSubmesh sm)
    {
        if (sm.DescriptorSet.Handle != 0) return;
        sm.DescriptorSet = AllocateSet(sm.AlbedoTexId, sm.NormalHeightTexId);
    }

    private void EnsureImpostorDescriptor(FoliageModelAsset model)
    {
        if (model.ImpostorDescriptorSet.Handle != 0) return;
        model.ImpostorDescriptorSet = AllocateSet(model.ImpostorAlbedoTexId, model.ImpostorNormalDepthTexId);
    }

    private unsafe DescriptorSet AllocateSet(uint albedoTexId, uint normalTexId)
    {
        if (!_pipeline.DescriptorSetLayouts.TryGetValue(DescriptorLayoutId, out var layout)) return default;
        var alb = _textures.GetTexture(albedoTexId);
        var nrm = _textures.GetTexture(normalTexId);
        if (alb == null || nrm == null) return default;

        DescriptorSetAllocateInfo alloc = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _pool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };
        if (_vulkan.Vk.AllocateDescriptorSets(_vulkan.Device, &alloc, out DescriptorSet set) != Result.Success)
        {
            LogError("[FoliageRenderPass] Descriptor pool exhausted.");
            return default;
        }

        DescriptorBufferInfo bufInfo = new() { Buffer = InstanceSsbo.Handle, Offset = 0, Range = Vk.WholeSize };
        DescriptorImageInfo albInfo = new() { Sampler = alb.Sampler, ImageView = alb.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        DescriptorImageInfo nrmInfo = new() { Sampler = nrm.Sampler, ImageView = nrm.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

        var writes = stackalloc WriteDescriptorSet[3];
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &bufInfo
        };
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &albInfo
        };
        writes[2] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = 2,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &nrmInfo
        };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 3, writes, 0, null);
        return set;
    }

    public unsafe void Dispose()
    {
        DestroyHiZ();
        if (_hizSampler.Handle != 0)
        {
            _vulkan.Vk.DestroySampler(_vulkan.Device, _hizSampler, null);
            _hizSampler = default;
        }
        _cullProg?.Dispose();
        _hizProg?.Dispose();
        if (_pool.Handle != 0)
        {
            _vulkan.Vk.DestroyDescriptorPool(_vulkan.Device, _pool, null);
            _pool = default;
        }
        InstanceSsbo?.Dispose();
        _candidateSsbo?.Dispose();
        _metaSsbo?.Dispose();
        _batchMapSsbo?.Dispose();
        _indirectBuf?.Dispose();
    }
}
