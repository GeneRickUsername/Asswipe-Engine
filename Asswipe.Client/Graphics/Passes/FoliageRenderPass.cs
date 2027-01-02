using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Foliage;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Graphics.Passes;

[StructLayout(LayoutKind.Sequential)]
public struct GpuFoliageInstance
{
    public Vector4 PosScale;   // xyz = position relative to camera (m), w = uniform scale (LOD0) or billboard radius (impostor)
    public Vector4 Rotation;   // xyzw = unit quaternion
    public Vector4 TintPhase;  // rgb = biome/instance tint, a = wind phase (rad)
    public Vector4 FadeParams; // x = fade [0..1], y = fadePolarity (0=fadeOut, 1=fadeIn), z = distance (m), w = 0
}

/// <summary>
/// GPU-instanced planetary foliage &amp; auto-baked hemi-octahedral impostor pass.
/// Draws up to <see cref="MaxInstancesPerFrame"/> instances directly into the G-buffer (albedo, normal, material/SSS,
/// reversed-Z depth) right after solid terrain and before translucent ocean/puddles.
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
    private const uint MaxDescriptorSets = 512;

    [StructLayout(LayoutKind.Sequential)]
    private struct FoliagePushConstants
    {
        public Matrix4x4 ViewProj;
        public Vector4 WindTime;   // x = time, y = windStrength, z = windFlutter, w = alphaCutoff
        public Vector4 MatParams;  // x = roughness, y = materialId/255, z = flags, w = pomDepth
        public Vector4 TintCurv;   // rgb = tint, w = silhouetteCurvature
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ImpostorPushConstants
    {
        public Matrix4x4 ViewProj;
        public Vector4 GridParams; // x = gridSize, y = materialId/255, z = roughness, w = alphaCutoff
        public Vector4 WindTime;   // x = time, y = windStrength, z = sss, w = specular
        public Vector4 TintExtra;  // rgb = tint, w = 0
    }

    public readonly record struct Batch(FoliageModelAsset Model, int FirstInstance, int Count);

    public VulkanBuffer InstanceSsbo { get; private set; } = null!;
    public uint FrameRegionCount { get; private set; } = 1;

    /// <summary>Stats from the most recent <see cref="Record"/> call.</summary>
    public int Lod0Drawn { get; private set; }
    public int ImpostorsDrawn { get; private set; }

    private DescriptorPool _pool;
    private bool _missingPipelineWarned;
    private readonly Queue<(DescriptorSet Set, long Until)> _released = new();
    private long _recorded;

    private GpuFoliageInstance[] _staged = Array.Empty<GpuFoliageInstance>();
    private int _stagedCount;
    private readonly List<Batch> _lod0Batches = new(16);
    private readonly List<Batch> _impostorBatches = new(16);

    public int RegionBase(uint frameIndex) => (int)(frameIndex % FrameRegionCount) * MaxInstancesPerFrame;

    public unsafe void Initialize(uint framesInFlight = 2)
    {
        FrameRegionCount = Math.Max(1u, framesInFlight);
        InstanceSsbo = _buffer.CreateBuffer(
            size: FrameRegionCount * MaxInstancesPerFrame * (ulong)Marshal.SizeOf<GpuFoliageInstance>(),
            usage: BufferUsageFlags.StorageBufferBit,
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
    }

    /// <summary>Stages this frame's LOD0 and Impostor batches (uploaded to SSBO during <see cref="Record"/>).</summary>
    public void Stage(GpuFoliageInstance[] instances, int count, IReadOnlyList<Batch> lod0Batches, IReadOnlyList<Batch> impostorBatches)
    {
        _staged = instances;
        _stagedCount = Math.Min(count, Math.Min(instances.Length, MaxInstancesPerFrame));
        _lod0Batches.Clear();
        for (int i = 0; i < lod0Batches.Count; i++) _lod0Batches.Add(lod0Batches[i]);
        _impostorBatches.Clear();
        for (int i = 0; i < impostorBatches.Count; i++) _impostorBatches.Add(impostorBatches[i]);
    }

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

    public unsafe void Record(CommandBuffer cmd, uint frameIndex, Matrix4x4 viewFromEye, float timeSeconds)
    {
        Lod0Drawn = 0;
        ImpostorsDrawn = 0;
        FreeReleased();
        if (_stagedCount <= 0) return;

        int regionBase = RegionBase(frameIndex);
        _staged.AsSpan(0, _stagedCount).CopyTo(InstanceSsbo.GetMappedSpan<GpuFoliageInstance>().Slice(regionBase, _stagedCount));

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
                        TintCurv = new Vector4(sm.Tint.X, sm.Tint.Y, sm.Tint.Z, sp.SilhouetteCurvature)
                    };
                    vk.CmdPushConstants(cmd, pipe.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(FoliagePushConstants), &push);

                    Buffer vb = mesh.VertexBuffer;
                    ulong offset = 0;
                    vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &offset);
                    vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);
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
        if (_pool.Handle != 0)
        {
            _vulkan.Vk.DestroyDescriptorPool(_vulkan.Device, _pool, null);
            _pool = default;
        }
        InstanceSsbo?.Dispose();
    }
}
