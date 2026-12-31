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

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public struct SkinnedVert
    {
        public Vector3 Position;
        public Vector3 Normal;
    }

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
        public ulong LastPosedAddress;
        public bool Built;
        public long LastUsedFrame;
        public SkinnedVert[] Skinned = Array.Empty<SkinnedVert>();
    }

    private readonly record struct PendingBuild(
        Entry Entry,
        Vertex[] Source,
        Matrix4x4[] Palette,
        VulkanBuffer Positions,
        ulong PositionAddress,
        ulong IndexAddress,
        ulong ScratchAddress,
        bool IsUpdate);

    private readonly Vk _vk;
    private readonly Device _device;
    private readonly KhrAccelerationStructure _khrAccel;
    private readonly Dictionary<Entity, Entry> _entries = new();
    private readonly List<(Entry Entry, long RetireFrame)> _retired = new();
    private readonly List<Entity> _stale = new();
    private readonly List<PendingBuild> _pending = new();
    private AccelerationStructureGeometryKHR[] _geometries = [];
    private AccelerationStructureBuildGeometryInfoKHR[] _buildInfos = [];
    private AccelerationStructureBuildRangeInfoKHR[] _ranges = [];
    private nint[] _rangePtrs = [];
    private long _frame;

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
        _pending.Clear();

        for (int i = _retired.Count - 1; i >= 0; i--)
        {
            if (_retired[i].RetireFrame > _frame) continue;
            Destroy(_retired[i].Entry);
            _retired.RemoveAt(i);
        }
    }

    /// <summary>
    /// Prepares <paramref name="mesh"/>'s posed BLAS and queues skinning + BLAS build/refit for <see cref="EndFrame"/>.
    /// When <paramref name="skipSkin"/> is true and the BLAS is already built, reuses the existing BLAS with zero CPU/GPU work.
    /// </summary>
    public ulong GetOrUpdate(Entity entity, uint meshId, VulkanMeshAsset mesh, Matrix4x4[] palette, VulkanBufferManager buffers, bool skipSkin, out ulong posed)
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
                Skinned = new SkinnedVert[source.Length]
            };
            _entries[entity] = entry;
        }

        entry.LastUsedFrame = _frame;

        if (skipSkin && entry.Built && entry.LastPosedAddress != 0)
        {
            posed = entry.LastPosedAddress;
            return entry.DeviceAddress;
        }

        int slot = (int)(_frame % BufferedFrames);
        ulong positionBytes = (ulong)(sizeof(SkinnedVert) * source.Length);
        entry.Positions[slot] ??= buffers.CreateBuffer(
            positionBytes,
            BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        VulkanBuffer positions = entry.Positions[slot]!;
        ulong posAddress = buffers.GetBufferDeviceAddress(positions);
        if (mesh.IndexDeviceAddress == 0 && entry.IndexBuffer.Handle != 0)
            mesh.IndexDeviceAddress = buffers.GetBufferDeviceAddress(entry.IndexBuffer);
        ulong indexAddress = mesh.IndexDeviceAddress;
        entry.LastPosedAddress = posAddress;
        posed = posAddress;

        if (!entry.Built)
        {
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
                        VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = posAddress },
                        VertexStride = (ulong)sizeof(SkinnedVert),
                        MaxVertex = (uint)source.Length - 1,
                        IndexType = IndexType.Uint32,
                        IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = indexAddress }
                    }
                }
            };
            uint primitiveCount = entry.IndexCount / 3;
            AccelerationStructureBuildGeometryInfoKHR sizeQuery = new()
            {
                SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
                Type = AccelerationStructureTypeKHR.BottomLevelKhr,
                Flags = BuildAccelerationStructureFlagsKHR.AllowUpdateBitKhr | BuildAccelerationStructureFlagsKHR.PreferFastBuildBitKhr,
                Mode = BuildAccelerationStructureModeKHR.BuildKhr,
                GeometryCount = 1,
                PGeometries = &geometry
            };
            AccelerationStructureBuildSizesInfoKHR sizes = new() { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
            _khrAccel.GetAccelerationStructureBuildSizes(_device, AccelerationStructureBuildTypeKHR.DeviceKhr, &sizeQuery, &primitiveCount, &sizes);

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

        ulong scratchAddress = buffers.GetBufferDeviceAddress(entry.Scratch!);
        _pending.Add(new PendingBuild(entry, source, palette, positions, posAddress, indexAddress, scratchAddress, entry.Built));
        entry.Built = true;
        return entry.DeviceAddress;
    }

    /// <summary>
    /// Skins all queued meshes in parallel, records one batched BLAS build/refit command, emits the BLAS -> TLAS barrier,
    /// and retires entries not used this frame.
    /// </summary>
    public void EndFrame(CommandBuffer cmd)
    {
        int count = _pending.Count;
        if (count > 0)
        {
            if (count > 1)
            {
                Parallel.For(0, count, i =>
                {
                    var p = _pending[i];
                    Skin(p.Source, p.Palette, p.Entry.Skinned);
                    p.Positions.MapAndCopy<SkinnedVert>(p.Entry.Skinned);
                });
            }
            else
            {
                var p = _pending[0];
                Skin(p.Source, p.Palette, p.Entry.Skinned);
                p.Positions.MapAndCopy<SkinnedVert>(p.Entry.Skinned);
            }

            if (_geometries.Length < count)
            {
                int cap = Math.Max(count, _geometries.Length * 2);
                _geometries = new AccelerationStructureGeometryKHR[cap];
                _buildInfos = new AccelerationStructureBuildGeometryInfoKHR[cap];
                _ranges = new AccelerationStructureBuildRangeInfoKHR[cap];
                _rangePtrs = new nint[cap];
            }

            fixed (AccelerationStructureGeometryKHR* pGeoms = _geometries)
            fixed (AccelerationStructureBuildGeometryInfoKHR* pInfos = _buildInfos)
            fixed (AccelerationStructureBuildRangeInfoKHR* pRanges = _ranges)
            fixed (nint* pRangePtrsRaw = _rangePtrs)
            {
                AccelerationStructureBuildRangeInfoKHR** rangePtrs = (AccelerationStructureBuildRangeInfoKHR**)pRangePtrsRaw;
                for (int i = 0; i < count; i++)
                {
                    var p = _pending[i];
                    pGeoms[i] = new AccelerationStructureGeometryKHR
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
                                VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = p.PositionAddress },
                                VertexStride = (ulong)sizeof(SkinnedVert),
                                MaxVertex = (uint)p.Source.Length - 1,
                                IndexType = IndexType.Uint32,
                                IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = p.IndexAddress }
                            }
                        }
                    };
                    pInfos[i] = new AccelerationStructureBuildGeometryInfoKHR
                    {
                        SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
                        Type = AccelerationStructureTypeKHR.BottomLevelKhr,
                        Flags = BuildAccelerationStructureFlagsKHR.AllowUpdateBitKhr | BuildAccelerationStructureFlagsKHR.PreferFastBuildBitKhr,
                        Mode = p.IsUpdate ? BuildAccelerationStructureModeKHR.UpdateKhr : BuildAccelerationStructureModeKHR.BuildKhr,
                        SrcAccelerationStructure = p.IsUpdate ? p.Entry.Handle : default,
                        DstAccelerationStructure = p.Entry.Handle,
                        GeometryCount = 1,
                        PGeometries = &pGeoms[i],
                        ScratchData = new DeviceOrHostAddressKHR { DeviceAddress = p.ScratchAddress }
                    };
                    pRanges[i] = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = p.Entry.IndexCount / 3 };
                    rangePtrs[i] = &pRanges[i];
                }

                _khrAccel.CmdBuildAccelerationStructures(cmd, (uint)count, pInfos, rangePtrs);
            }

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

        _pending.Clear();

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

    /// <summary>Linear blend skinning for positions only (used by CPU body/skin queries).</summary>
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

    /// <summary>Linear blend skinning for positions and smooth vertex normals, same formula as gbuffer.vert (weights renormalised).</summary>
    public static void Skin(ReadOnlySpan<Vertex> source, Matrix4x4[] palette, Span<SkinnedVert> destination)
    {
        int bones = palette.Length;
        for (int i = 0; i < source.Length; i++)
        {
            ref readonly Vertex v = ref source[i];
            Vector4 w = v.BoneWeights;
            float total = w.X + w.Y + w.Z + w.W;
            if (!(total > 0.001f))
            {
                destination[i] = new SkinnedVert { Position = v.Position, Normal = v.Normal };
                continue;
            }

            Vector3 p = Vector3.Zero;
            Vector3 n = Vector3.Zero;
            if (w.X > 0 && v.BoneIndices.X < bones)
            {
                ref readonly var m = ref palette[v.BoneIndices.X];
                p += Vector3.Transform(v.Position, m) * w.X;
                n += Vector3.TransformNormal(v.Normal, m) * w.X;
            }
            if (w.Y > 0 && v.BoneIndices.Y < bones)
            {
                ref readonly var m = ref palette[v.BoneIndices.Y];
                p += Vector3.Transform(v.Position, m) * w.Y;
                n += Vector3.TransformNormal(v.Normal, m) * w.Y;
            }
            if (w.Z > 0 && v.BoneIndices.Z < bones)
            {
                ref readonly var m = ref palette[v.BoneIndices.Z];
                p += Vector3.Transform(v.Position, m) * w.Z;
                n += Vector3.TransformNormal(v.Normal, m) * w.Z;
            }
            if (w.W > 0 && v.BoneIndices.W < bones)
            {
                ref readonly var m = ref palette[v.BoneIndices.W];
                p += Vector3.Transform(v.Position, m) * w.W;
                n += Vector3.TransformNormal(v.Normal, m) * w.W;
            }
            float nLenSq = n.LengthSquared();
            destination[i] = new SkinnedVert
            {
                Position = p / total,
                Normal = nLenSq > 1e-10f ? n / MathF.Sqrt(nLenSq) : v.Normal
            };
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
