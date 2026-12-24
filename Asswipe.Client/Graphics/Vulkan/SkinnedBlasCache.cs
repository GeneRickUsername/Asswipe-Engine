using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Graphics.Vulkan;

/// <summary>
/// Ray-tracing geometry for posed skinned meshes. A mesh's shared BLAS holds its bind pose, which is wrong for any
/// character that is animated or IK-driven (it shadowed as a second, bind-pose body). Instead each skinned entity gets
/// its own BLAS, built from vertices skinned on the CPU with this frame's palette and refitted (update mode) every frame.
///
/// Per entity: a host-visible position buffer per frame in flight (so the CPU never writes one a pending build is still
/// reading), one BLAS built with ALLOW_UPDATE, and a scratch buffer big enough for build and update. The mesh's own
/// index buffer is reused. Entries whose entity stops reporting are destroyed a few frames later, once no frame in
/// flight can still trace them.
/// </summary>
public sealed unsafe class SkinnedBlasCache : IDisposable
{
    private const int BufferedFrames = 3;
    private const int RetireAfterFrames = BufferedFrames + 1;

    private sealed class Entry
    {
        public uint MeshId;
        public int VertexCount;
        public uint IndexCount;
        public Buffer IndexBuffer;
        public readonly VulkanBuffer?[] Positions = new VulkanBuffer?[BufferedFrames];
        public VulkanBuffer? Storage;
        public VulkanBuffer? Scratch;
        public AccelerationStructureKHR Handle;
        public ulong DeviceAddress;
        public bool Built;
        public long LastUsedFrame;
        public Vector3[] Skinned = Array.Empty<Vector3>();
    }

    private readonly Vk _vk;
    private readonly Device _device;
    private readonly KhrAccelerationStructure _khrAccel;
    private readonly Dictionary<Entity, Entry> _entries = new();
    private readonly List<(Entry Entry, long RetireFrame)> _retired = new();
    private readonly List<Entity> _stale = new();
    private long _frame;
    private bool _pendingBuilds;

    public SkinnedBlasCache(Vk vk, Device device, KhrAccelerationStructure khrAccel)
    {
        _vk = vk;
        _device = device;
        _khrAccel = khrAccel;
    }

    /// <summary>Call once per frame before <see cref="GetOrUpdate"/>; frees entries no frame in flight can use any more.</summary>
    public void BeginFrame()
    {
        _frame++;
        _pendingBuilds = false;

        for (int i = _retired.Count - 1; i >= 0; i--)
        {
            if (_retired[i].RetireFrame > _frame) continue;
            Destroy(_retired[i].Entry);
            _retired.RemoveAt(i);
        }
    }

    /// <summary>
    /// Skins <paramref name="mesh"/>'s vertices with <paramref name="palette"/> and records a BLAS build or refit into
    /// <paramref name="cmd"/>. Returns the BLAS device address, or 0 when the mesh can't be skinned (caller falls back to
    /// the shared bind-pose BLAS only if the mesh draws in bind pose). <paramref name="posed"/>: where the skinned positions are.
    /// </summary>
    public ulong GetOrUpdate(CommandBuffer cmd, Entity entity, uint meshId, VulkanMeshAsset mesh, Matrix4x4[] palette, VulkanBufferManager buffers, out ulong posed)
    {
        posed = 0;
        Vertex[]? source = mesh.SkinSourceVertices;
        if (source == null || source.Length == 0 || mesh.IndexCount < 3 || palette.Length == 0)
            return 0;

        if (!_entries.TryGetValue(entity, out var entry) || entry.MeshId != meshId || entry.VertexCount != source.Length)
        {
            if (entry != null) Retire(entry);
            entry = new Entry
            {
                MeshId = meshId,
                VertexCount = source.Length,
                IndexCount = mesh.IndexCount,
                IndexBuffer = mesh.IndexBuffer,
                Skinned = new Vector3[source.Length]
            };
            _entries[entity] = entry;
        }

        entry.LastUsedFrame = _frame;
        Skin(source, palette, entry.Skinned);

        int slot = (int)(_frame % BufferedFrames);
        ulong positionBytes = (ulong)(sizeof(Vector3) * source.Length);
        entry.Positions[slot] ??= buffers.CreateBuffer(
            positionBytes,
            BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        VulkanBuffer positions = entry.Positions[slot]!;
        positions.MapAndCopy<Vector3>(entry.Skinned);
        posed = buffers.GetBufferDeviceAddress(positions.Handle);

        AccelerationStructureGeometryKHR geometry = new()
        {
            SType = StructureType.AccelerationStructureGeometryKhr,
            GeometryType = GeometryTypeKHR.TrianglesKhr,
            Flags = GeometryFlagsKHR.OpaqueBitKhr | GeometryFlagsKHR.NoDuplicateAnyHitInvocationBitKhr,
            Geometry = new AccelerationStructureGeometryDataKHR
            {
                Triangles = new AccelerationStructureGeometryTrianglesDataKHR
                {
                    SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr,
                    VertexFormat = Format.R32G32B32Sfloat,
                    VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = buffers.GetBufferDeviceAddress(positions.Handle) },
                    VertexStride = (ulong)sizeof(Vector3),
                    MaxVertex = (uint)source.Length - 1,
                    IndexType = IndexType.Uint32,
                    IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = buffers.GetBufferDeviceAddress(entry.IndexBuffer) }
                }
            }
        };

        uint primitiveCount = entry.IndexCount / 3;
        AccelerationStructureBuildGeometryInfoKHR buildInfo = new()
        {
            SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
            Type = AccelerationStructureTypeKHR.BottomLevelKhr,
            Flags = BuildAccelerationStructureFlagsKHR.AllowUpdateBitKhr | BuildAccelerationStructureFlagsKHR.PreferFastBuildBitKhr,
            Mode = entry.Built ? BuildAccelerationStructureModeKHR.UpdateKhr : BuildAccelerationStructureModeKHR.BuildKhr,
            GeometryCount = 1,
            PGeometries = &geometry
        };

        if (!entry.Built)
        {
            AccelerationStructureBuildSizesInfoKHR sizes = new() { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
            _khrAccel.GetAccelerationStructureBuildSizes(_device, AccelerationStructureBuildTypeKHR.DeviceKhr, &buildInfo, &primitiveCount, &sizes);

            entry.Storage = buffers.CreateBuffer(
                sizes.AccelerationStructureSize,
                BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.DeviceLocalBit);
            entry.Scratch = buffers.CreateBuffer(
                Math.Max(sizes.BuildScratchSize, sizes.UpdateScratchSize),
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.DeviceLocalBit);

            AccelerationStructureCreateInfoKHR createInfo = new()
            {
                SType = StructureType.AccelerationStructureCreateInfoKhr,
                Buffer = entry.Storage.Handle,
                Size = sizes.AccelerationStructureSize,
                Type = AccelerationStructureTypeKHR.BottomLevelKhr
            };
            if (_khrAccel.CreateAccelerationStructure(_device, &createInfo, null, out var handle) != Result.Success)
                throw new Exception("[SkinnedBlasCache] Failed to create skinned BLAS.");
            entry.Handle = handle;

            AccelerationStructureDeviceAddressInfoKHR addressInfo = new()
            {
                SType = StructureType.AccelerationStructureDeviceAddressInfoKhr,
                AccelerationStructure = handle
            };
            entry.DeviceAddress = _khrAccel.GetAccelerationStructureDeviceAddress(_device, &addressInfo);
        }
        else
        {
            buildInfo.SrcAccelerationStructure = entry.Handle;
        }

        buildInfo.DstAccelerationStructure = entry.Handle;
        buildInfo.ScratchData = new DeviceOrHostAddressKHR { DeviceAddress = buffers.GetBufferDeviceAddress(entry.Scratch!.Handle) };

        AccelerationStructureBuildRangeInfoKHR range = new() { PrimitiveCount = primitiveCount };
        AccelerationStructureBuildRangeInfoKHR* pRange = &range;
        _khrAccel.CmdBuildAccelerationStructures(cmd, 1, &buildInfo, &pRange);

        entry.Built = true;
        _pendingBuilds = true;
        return entry.DeviceAddress;
    }

    /// <summary>
    /// Makes this frame's BLAS builds visible to the TLAS build that follows, and retires entries not used this frame.
    /// </summary>
    public void EndFrame(CommandBuffer cmd)
    {
        if (_pendingBuilds)
        {
            MemoryBarrier barrier = new()
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr,
                DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
            };
            _vk.CmdPipelineBarrier(cmd,
                PipelineStageFlags.AccelerationStructureBuildBitKhr, PipelineStageFlags.AccelerationStructureBuildBitKhr,
                0, 1, &barrier, 0, null, 0, null);
        }

        _stale.Clear();
        foreach (var (entity, entry) in _entries)
        {
            if (entry.LastUsedFrame != _frame) _stale.Add(entity);
        }

        foreach (var entity in _stale)
        {
            Retire(_entries[entity]);
            _entries.Remove(entity);
        }
    }

    /// <summary>Linear blend skinning, same formula as gbuffer.vert (weights renormalised).</summary>
    public static void Skin(ReadOnlySpan<Vertex> source, Matrix4x4[] palette, Span<Vector3> destination)
    {
        int bones = palette.Length;
        for (int i = 0; i < source.Length; i++)
        {
            ref readonly Vertex v = ref source[i];
            Vector4 w = v.BoneWeights;
            float total = w.X + w.Y + w.Z + w.W;
            if (!(total > 0.001f))
            {
                destination[i] = v.Position;
                continue;
            }

            Vector3 p = Vector3.Zero;
            if (w.X > 0 && v.BoneIndices.X < bones) p += Vector3.Transform(v.Position, palette[v.BoneIndices.X]) * w.X;
            if (w.Y > 0 && v.BoneIndices.Y < bones) p += Vector3.Transform(v.Position, palette[v.BoneIndices.Y]) * w.Y;
            if (w.Z > 0 && v.BoneIndices.Z < bones) p += Vector3.Transform(v.Position, palette[v.BoneIndices.Z]) * w.Z;
            if (w.W > 0 && v.BoneIndices.W < bones) p += Vector3.Transform(v.Position, palette[v.BoneIndices.W]) * w.W;
            destination[i] = p / total;
        }
    }

    private void Retire(Entry entry) => _retired.Add((entry, _frame + RetireAfterFrames));

    private void Destroy(Entry entry)
    {
        if (entry.Handle.Handle != 0) _khrAccel.DestroyAccelerationStructure(_device, entry.Handle, null);
        entry.Storage?.Dispose();
        entry.Scratch?.Dispose();
        foreach (var buffer in entry.Positions) buffer?.Dispose();
    }

    public void Dispose()
    {
        foreach (var entry in _entries.Values) Destroy(entry);
        foreach (var (entry, _) in _retired) Destroy(entry);
        _entries.Clear();
        _retired.Clear();
    }
}
