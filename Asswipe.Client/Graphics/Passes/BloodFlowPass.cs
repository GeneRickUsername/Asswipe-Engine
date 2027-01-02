using System.Numerics;
using System.Runtime.InteropServices;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Silk.NET.Maths;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Fluids running down the skin, simulated on the GPU (blood_flow.comp). It says blood for short: every parcel remembers which
/// fluid it is, and water washes blood off. What reaches a place where its body touches another (<see cref="SetContacts"/>)
/// leaves the skin as a drip does, and says where it goes.
/// <para>
/// Blood that leaves a wound becomes parcels: points on the body's surface (a triangle and barycentrics), up to
/// <see cref="ParcelsPerBody"/> per body. Each frame every parcel is skinned with its body's palette (the same bones the
/// g-buffer draws with), slides the way gravity pulls along that skin, fast on vertical skin and not at all on level
/// skin, and crosses into the neighbouring triangle at an edge. Triangles are linked by position, so a parcel runs
/// straight across UV seams. It leaves blood in its body's layer of the <see cref="BodyDamageTextures"/> array itself, at
/// the UV it is at: the fluid amount (B) goes up and the fluid type (A) turns to blood, through the array's R32_UINT view
/// (one packed texel per uint, added to atomically). A texel takes blood until it is full, then the blood runs on over it.
/// On level skin, or when it stops getting anywhere, a parcel pools and spreads out. At an open edge of the mesh it drips
/// off, and a pool that has run out of room (or out of time) with blood left throws the rest off too: those come back to
/// the CPU (<see cref="TakeDrips"/>) a few frames later, with the blood they carry, as drip particles.
/// </para>
/// <para>
/// The CPU only queues new parcels (<see cref="Emit"/>) and says which bodies are live this frame
/// (<see cref="SetBody"/>), so the cost no longer grows with the bodies on screen. The g-buffer reads the blood straight
/// from the damage texture.
/// </para>
/// </summary>
public sealed unsafe class BloodFlowPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;

    public const int Size = BodyDamageTextures.Size;
    public const int Layers = BodyDamageTextures.MaxBodies + 1;
    public const int ParcelsPerBody = 64;
    public const int MaxEmitsPerFrame = 256;
    public const int MaxDripsPerFrame = 64;
    /// <summary>Places where one body touches others that its fluids can cross at.</summary>
    public const int MaxContacts = 8;
    private const uint ArrivedFlag = 2;
    private const int FluidShift = 4;

    /// <summary>Where a body touches another one: what runs within <paramref name="Reach"/> (m) of it goes over to <paramref name="With"/>.</summary>
    /// <param name="Gap">How far they are apart there. The closest ones count when there are too many.</param>
    public readonly record struct Contact(Vector3D<double> At, float Reach, float Gap, Entity With);

    /// <summary>What left a body's skin (full texels' worth): <paramref name="Blood"/> is the blood in the <paramref name="Volume"/> that water took along.</summary>
    /// <param name="With">The body it goes over to. Null: it falls.</param>
    public readonly record struct Drip(Vector3 MeshPoint, int Layer, float Volume, byte Fluid, float Blood, Entity With);
    /// <summary>Units of a full texel: the damage texture's fluid amount (B) is one byte.</summary>
    public const uint Full = BodyDamageTextures.FluidFull;

    public const int MaxVertices = 1 << 18;
    public const int MaxTriangles = 1 << 18;
    public const int MaxNormalTexels = 1 << 20;

    // ---- tuning (BodyDamageSystem forwards its fields here each frame)
    public float RunSpeed = 0.35f;
    public float PoolSlope = 0.22f;
    /// <summary>Share of a full texel a texel keeps from a parcel crossing it.</summary>
    public float TrailDeposit = 0.18f;
    /// <summary>Share of a full texel of blood that water crossing it takes along.</summary>
    public float WaterWash = 0.35f;
    public float StuckSeconds = 0.75f;
    public float ParcelLife = 8f;
    public bool Enabled = true;
    /// <summary>Seconds for a full film of water (255 units) to dry/evaporate in open air (wet mud -> matte cracked dry mud).</summary>
    public float DrySeconds = 55f;
    private readonly List<int> _dryLayers = new();
    private float _dryAccum;

    /// <summary>Queue a resident layer for GPU water drying/snow melting on the next dry tick.</summary>
    public void QueueDryLayers(IEnumerable<int> layers)
    {
        _dryLayers.Clear();
        _dryLayers.AddRange(layers);
    }

    public VulkanBuffer Vertices { get; private set; } = null!;
    public VulkanBuffer Triangles { get; private set; } = null!;
    public VulkanBuffer NormalMaps { get; private set; } = null!;
    public VulkanBuffer Bodies { get; private set; } = null!;
    public VulkanBuffer Parcels { get; private set; } = null!;
    public VulkanBuffer Emits { get; private set; } = null!;
    public VulkanBuffer Drips { get; private set; } = null!;


    private DescriptorSetLayout _setLayout;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;
    private DescriptorPool _pool;
    private DescriptorSet _set;
    private uint _frames = 1;
    private bool _initialized;

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuVertex { public Vector4 PosU, NrmV; public uint B0, B1, B2, B3; public Vector4 Weights; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuBody
    {
        // Mirrors Body in blood_flow.comp.
        public uint FirstVertex, FirstTriangle, TriangleCount, BoneOffset;
        public Vector4 Gravity;
        public uint NormalFirst, NormalWidth, NormalHeight, Generation;
        public Vector4 Params;
        public fixed float Contacts[MaxContacts * 4];
        public fixed float ContactWith[MaxContacts];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuEmit { public uint Slot, Tri; public float B1, B2, Volume; public uint Body, Generation, Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float Dt;
        public uint Mode, Count, BodyBase, EmitBase, DripBase, DripRegion, DripCapacity;
        public float RunSpeed, PoolSlope, Trail, StuckSeconds, Life, Full, Wash, Pad;
    }

    /// <summary>A mesh's place in the shared vertex and triangle buffers.</summary>
    public sealed class MeshRecord
    {
        public uint FirstVertex, FirstTriangle, TriangleCount;
        public uint NormalFirst, NormalWidth, NormalHeight;
        public float NormalStrength;
        /// <summary>m² of skin per damage texel (bind pose): turns litres into film.</summary>
        public float TexelArea;
    }

    private readonly Dictionary<VulkanMeshAsset, MeshRecord> _meshes = new();
    private int _vertexCount, _triangleCount, _normalTexels;

    private readonly (Entity Entity, MeshRecord? Mesh)[] _bodies = new (Entity, MeshRecord?)[Layers];
    private readonly uint[] _generation = new uint[Layers];
    private readonly List<GpuEmit> _emits = new();
    private readonly int[] _nextSlot = new int[Layers];
    private readonly List<Drip> _drips = new();
    private readonly List<Contact>?[] _contacts = new List<Contact>?[Layers];
    private readonly Dictionary<int, Entity> _touching = new();
    private long _lastTicks;

    /// <summary>Parcels emitted and drips read back so far (tests, debug).</summary>
    public long ParcelsEmitted { get; private set; }
    public long DripsRead { get; private set; }
    public int LastEmits { get; private set; }

    public void Initialize(uint framesInFlight)
    {
        _frames = Math.Clamp(framesInFlight, 1u, 4u);
        var host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        Vertices = _buffers.CreateBuffer((ulong)(MaxVertices * sizeof(GpuVertex)), BufferUsageFlags.StorageBufferBit, host);
        Triangles = _buffers.CreateBuffer((ulong)MaxTriangles * 6 * sizeof(uint), BufferUsageFlags.StorageBufferBit, host);
        NormalMaps = _buffers.CreateBuffer((ulong)MaxNormalTexels * sizeof(uint), BufferUsageFlags.StorageBufferBit, host);
        Bodies = _buffers.CreateBuffer(_frames * (ulong)(Layers * sizeof(GpuBody)), BufferUsageFlags.StorageBufferBit, host);
        Emits = _buffers.CreateBuffer(_frames * (ulong)(MaxEmitsPerFrame * sizeof(GpuEmit)), BufferUsageFlags.StorageBufferBit, host);
        Drips = _buffers.CreateBuffer(16 + _frames * (ulong)MaxDripsPerFrame * 32, BufferUsageFlags.StorageBufferBit, host);
        Parcels = _buffers.CreateBuffer((ulong)(Layers * ParcelsPerBody * 48), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.DeviceLocalBit);
        Bodies.GetMappedSpan<byte>().Clear();
        Drips.GetMappedSpan<byte>().Clear();

        CreatePipeline();
        CreateSet();

        CommandBuffer cmd = _buffers.BeginSingleTimeCommands();
        _vulkan.Vk.CmdFillBuffer(cmd, Parcels.Handle, 0, Vk.WholeSize, 0);
        _buffers.EndSingleTimeCommands(cmd);
        _lastTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        _initialized = true;
    }

    // =========================================================================================================
    // Pipeline and descriptors
    // =========================================================================================================

    private void CreatePipeline()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        _setLayout = FoxPipelineFactory.CreateDescriptorSetLayout(vk, device,
            FoxPipelineFactory.Binding(0, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(1, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(2, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(3, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(4, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(5, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(6, DescriptorType.StorageImage, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(7, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(8, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit));

        PushConstantRange range = new() { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(Push) };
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
            throw new Exception("[BloodFlowPass] Failed to create the pipeline layout.");

        using var compiler = new RuntimeShaderCompiler();
        byte[] spirv = compiler.LoadShaderFromFile("Assets/Shaders/blood_flow.comp", ShaderKind.ComputeShader);
        fixed (byte* code = spirv)
        {
            ShaderModuleCreateInfo moduleInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)spirv.Length, PCode = (uint*)code };
            if (vk.CreateShaderModule(device, &moduleInfo, null, out ShaderModule module) != Result.Success)
                throw new Exception("[BloodFlowPass] Failed to create the shader module.");
            byte* entry = (byte*)Marshal.StringToHGlobalAnsi("main");
            ComputePipelineCreateInfo pipelineInfo = new()
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = entry },
                Layout = _pipelineLayout
            };
            Result result = vk.CreateComputePipelines(device, _vulkan.PipelineCache, 1, &pipelineInfo, null, out _pipeline);
            Marshal.FreeHGlobal((IntPtr)entry);
            vk.DestroyShaderModule(device, module, null);
            if (result != Result.Success) throw new Exception("[BloodFlowPass] Failed to create the compute pipeline.");
        }
    }

    private void CreateSet()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[2];
        sizes[0] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 8 };
        sizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = 1 };
        DescriptorPoolCreateInfo poolInfo = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 2, PPoolSizes = sizes };
        if (vk.CreateDescriptorPool(device, &poolInfo, null, out _pool) != Result.Success) throw new Exception("[BloodFlowPass] Failed to create the descriptor pool.");
        DescriptorSetLayout layout = _setLayout;
        DescriptorSetAllocateInfo allocInfo = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &layout };
        if (vk.AllocateDescriptorSets(device, &allocInfo, out _set) != Result.Success) throw new Exception("[BloodFlowPass] Failed to allocate the descriptor set.");
    }

    private bool _boundBones;

    /// <summary>
    /// Points binding 2 at the g-buffer's bone palette buffer (it exists after the g-buffer pass is set up) and binding 6
    /// at the damage texture array's R32_UINT view (<see cref="BodyDamageTextures.StorageView"/>), where the blood goes.
    /// </summary>
    public void BindBones(VulkanBuffer bones, ImageView damage)
    {
        var buffers = new[] { Vertices, Triangles, bones, Bodies, Parcels, Emits, Drips, NormalMaps };
        uint[] bindings = { 0, 1, 2, 3, 4, 5, 7, 8 };
        DescriptorBufferInfo* infos = stackalloc DescriptorBufferInfo[8];
        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[9];
        for (int i = 0; i < 8; i++)
        {
            infos[i] = new DescriptorBufferInfo { Buffer = buffers[i].Handle, Offset = 0, Range = Vk.WholeSize };
            writes[i] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = bindings[i], DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &infos[i] };
        }
        DescriptorImageInfo image = new() { ImageView = damage, ImageLayout = ImageLayout.General };
        writes[8] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &image };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 9, writes, 0, null);
        _boundBones = true;
    }

    // =========================================================================================================
    // Meshes
    // =========================================================================================================

    /// <summary>
    /// The mesh's place in the shared buffers, uploading it (vertices, triangles and the triangles across each edge,
    /// linked by position so UV seams join) the first time. Null when the buffers are full or it has no CPU copy.
    /// </summary>
    public MeshRecord? MeshFor(VulkanMeshAsset mesh, float metresPerUnit)
    {
        if (_meshes.TryGetValue(mesh, out var record)) return record;
        if (!_initialized || mesh.SkinSourceVertices is not { Length: > 0 } v || mesh.SkinSourceIndices is not { Length: >= 3 } idx) return null;
        int triCount = idx.Length / 3;
        if (_vertexCount + v.Length > MaxVertices || _triangleCount + triCount > MaxTriangles)
        {
            LogWarning("Blood flow mesh buffers are full; this mesh's blood does not run.");
            return null;
        }

        var verts = Vertices.GetMappedSpan<GpuVertex>().Slice(_vertexCount, v.Length);
        for (int i = 0; i < v.Length; i++)
        {
            ref readonly var s = ref v[i];
            verts[i] = new GpuVertex
            {
                PosU = new Vector4(s.Position, s.UV0.X),
                NrmV = new Vector4(s.Normal, s.UV0.Y),
                B0 = s.BoneIndices.X,
                B1 = s.BoneIndices.Y,
                B2 = s.BoneIndices.Z,
                B3 = s.BoneIndices.W,
                Weights = s.BoneWeights
            };
        }

        // Weld by position, then link each edge to the other triangle that shares it.
        var weld = new int[v.Length];
        var byPos = new Dictionary<(int, int, int), int>();
        for (int i = 0; i < v.Length; i++)
        {
            var p = v[i].Position * 1e5f;
            var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));
            if (!byPos.TryGetValue(key, out int w)) byPos[key] = w = i;
            weld[i] = w;
        }
        var edges = new Dictionary<(int, int), int>(triCount * 3);
        var tris = Triangles.GetMappedSpan<uint>().Slice(_triangleCount * 6, triCount * 6);
        for (int t = 0; t < triCount; t++)
        {
            for (int k = 0; k < 3; k++) tris[t * 6 + k] = idx[t * 3 + k];
            for (int k = 0; k < 3; k++) tris[t * 6 + 3 + k] = uint.MaxValue;
        }
        for (int t = 0; t < triCount; t++)
        {
            for (int k = 0; k < 3; k++)
            {
                // Edge opposite vertex k.
                int a = weld[idx[t * 3 + (k + 1) % 3]], b = weld[idx[t * 3 + (k + 2) % 3]];
                if (a == b) continue;
                var key = a < b ? (a, b) : (b, a);
                if (edges.TryGetValue(key, out int other))
                {
                    int ot = other / 3, ok = other % 3;
                    if (tris[ot * 6 + 3 + ok] == uint.MaxValue && ot != t)
                    {
                        tris[ot * 6 + 3 + ok] = (uint)t;
                        tris[t * 6 + 3 + k] = (uint)ot;
                    }
                }
                else edges[key] = t * 3 + k;
            }
        }

        record = new MeshRecord
        {
            FirstVertex = (uint)_vertexCount,
            FirstTriangle = (uint)_triangleCount,
            TriangleCount = (uint)triCount,
            TexelArea = SkinTexelArea(v, idx, metresPerUnit)
        };
        _vertexCount += v.Length;
        _triangleCount += triCount;
        _meshes[mesh] = record;
        if (_pendingNormalMaps.Remove(mesh, out var nm)) ApplyNormalMap(record, nm.rgba, nm.w, nm.h, nm.strength);
        return record;
    }

    private readonly Dictionary<VulkanMeshAsset, (byte[] rgba, int w, int h, float strength)> _pendingNormalMaps = new();

    /// <summary>A tangent-space normal map (RGBA8, on UV0) that bends the flow on this mesh; null clears it.</summary>
    public void SetNormalMap(VulkanMeshAsset mesh, byte[]? rgba, int width, int height, float strength)
    {
        if (rgba == null || rgba.Length < width * height * 4)
        {
            _pendingNormalMaps.Remove(mesh);
            if (_meshes.TryGetValue(mesh, out var r)) r.NormalHeight = 0;
            return;
        }
        if (_meshes.TryGetValue(mesh, out var record)) ApplyNormalMap(record, rgba, width, height, strength);
        else _pendingNormalMaps[mesh] = (rgba, width, height, strength);
    }

    private void ApplyNormalMap(MeshRecord record, byte[] rgba, int w, int h, float strength)
    {
        int texels = w * h;
        if (_normalTexels + texels > MaxNormalTexels) { LogWarning("Blood flow normal map buffer is full."); return; }
        var dst = NormalMaps.GetMappedSpan<uint>().Slice(_normalTexels, texels);
        for (int i = 0; i < texels; i++) dst[i] = BitConverter.ToUInt32(rgba, i * 4);
        record.NormalFirst = (uint)_normalTexels;
        record.NormalWidth = (uint)w;
        record.NormalHeight = (uint)h;
        record.NormalStrength = strength;
        _normalTexels += texels; // a replaced map's texels are not reused; maps are set rarely
    }

    private static float SkinTexelArea(Vertex[] v, uint[] idx, float scale)
    {
        double area = 0, uvArea = 0;
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            uint a = idx[t], b = idx[t + 1], c = idx[t + 2];
            if (a >= v.Length || b >= v.Length || c >= v.Length) continue;
            area += Vector3.Cross(v[b].Position - v[a].Position, v[c].Position - v[a].Position).Length() * 0.5;
            Vector2 e1 = v[b].UV0 - v[a].UV0, e2 = v[c].UV0 - v[a].UV0;
            uvArea += MathF.Abs(e1.X * e2.Y - e1.Y * e2.X) * 0.5;
        }
        double texels = Math.Max(uvArea * Size * Size, 1.0);
        return (float)Math.Max(area * scale * scale / texels, 1e-9);
    }

    // =========================================================================================================
    // Per frame
    // =========================================================================================================

    /// <summary>Marks <paramref name="layer"/> as <paramref name="entity"/>'s this frame (call every frame it has blood).</summary>
    public void SetBody(int layer, Entity entity, MeshRecord mesh)
    {
        if ((uint)layer >= Layers || layer == 0) return;
        _bodies[layer] = (entity, mesh);
        if (_generation[layer] == 0) _generation[layer] = 1;
    }

    /// <summary>
    /// Drops a layer's parcels (the layer changed hands, or its blood was washed off). The blood already on the skin is the
    /// damage texture's, which wipes it itself.
    /// </summary>
    public void ResetLayer(int layer)
    {
        if ((uint)layer >= Layers || layer == 0) return;
        _generation[layer] = (_generation[layer] + 1) & 0xFFFFFF;
        if (_generation[layer] == 0) _generation[layer] = 1;
        _bodies[layer] = default;
    }

    /// <summary>Where the body with this layer touches others in this frame, the closest first.</summary>
    public void SetContacts(int layer, IEnumerable<Contact> contacts)
    {
        if ((uint)layer >= Layers || layer == 0) return;
        var mine = _contacts[layer] ??= new List<Contact>(MaxContacts);
        mine.Clear();
        mine.AddRange(contacts.Take(MaxContacts));
    }

    /// <summary>Queues a parcel of <paramref name="volume"/> full texels at a point of the body's surface.</summary>
    /// <param name="arrived">It came over from a body that touches this one there, so it stays on this one until it is away from there.</param>
    public bool Emit(int layer, uint triangle, float b1, float b2, float volume, byte fluid = BodyDamageTextures.FluidBlood, bool arrived = false)
    {
        if ((uint)layer >= Layers || layer == 0 || _emits.Count >= MaxEmitsPerFrame || !(volume > 0f)) return false;
        if (_generation[layer] == 0) _generation[layer] = 1;
        int slot = layer * ParcelsPerBody + _nextSlot[layer];
        _nextSlot[layer] = (_nextSlot[layer] + 1) % ParcelsPerBody; // the oldest gives way
        _emits.Add(new GpuEmit { Slot = (uint)slot, Tri = triangle, B1 = b1, B2 = b2, Volume = volume * Full, Body = (uint)layer, Generation = _generation[layer], Flags = (uint)fluid << FluidShift | (arrived ? ArrivedFlag : 0u) });
        ParcelsEmitted++;
        return true;
    }

    /// <summary>
    /// Drips read back since the last call: where they left the skin (mesh space), the body's layer and the blood they
    /// carry (full texels' worth).
    /// </summary>
    public List<Drip> TakeDrips()
    {
        var list = new List<Drip>(_drips);
        _drips.Clear();
        return list;
    }

    /// <summary>Which way blood runs on a body.</summary>
    public Func<Entity, Vector3> GravityOf = _ => -Vector3.UnitY;

    /// <summary>
    /// Records the frame's blood: new parcels, one step of every parcel. Outside any rendering pass, after the
    /// bone palettes are written and before the g-buffer pass. The frame's fence must have been waited on.
    /// </summary>
    public void Record(CommandBuffer cmd, uint frameIndex)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((now - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency), 0f, 0.1f);
        _lastTicks = now;
        if (!_initialized || !_boundBones) return;
        var vk = _vulkan.Vk;
        uint region = frameIndex % _frames;

        // Drips this region's last frame reported (its fence is done).
        var counts = Drips.GetMappedSpan<uint>();
        uint dripCount = Math.Min(counts[(int)region], MaxDripsPerFrame);
        if (dripCount > 0)
        {
            var slots = Drips.GetMappedSpan<Vector4>().Slice(1 + (int)region * MaxDripsPerFrame * 2, (int)dripCount * 2);
            for (int k = 0; k < (int)dripCount; k++)
            {
                Vector4 d = slots[k * 2], v = slots[k * 2 + 1];
                _drips.Add(new Drip(new Vector3(d.X, d.Y, d.Z), (int)d.W, v.X / Full, (byte)v.Y, v.Z / Full, _touching.GetValueOrDefault((int)v.W, Entity.Null)));
            }
            DripsRead += dripCount;
        }
        counts[(int)region] = 0;

        // Bodies: this frame's bone offsets and gravity in each body's mesh space.
        int bodyBase = (int)region * Layers;
        var bodies = Bodies.GetMappedSpan<GpuBody>().Slice(bodyBase, Layers);
        bool any = false;
        for (int l = 0; l < Layers; l++)
        {
            var (entity, mesh) = _bodies[l];
            if (l == 0 || mesh == null || !entity.IsAlive() || !entity.Has<TransformComponent>()) { bodies[l] = default; continue; }
            Matrix4x4 rotScale = entity.Get<TransformComponent>().WorldMatrix.ToFloat() with { M41 = 0, M42 = 0, M43 = 0 };
            float scale = MathF.Max(new Vector3(rotScale.M11, rotScale.M12, rotScale.M13).Length(), 1e-6f);
            Vector3 g = GravityOf(entity);
            if (Matrix4x4.Invert(rotScale, out var inv)) g = Vector3.TransformNormal(g, inv);
            g = g.LengthSquared() > 1e-12f ? Vector3.Normalize(g) : -Vector3.UnitY;
            uint bones = entity.Has<SkinnedMeshComponent>() ? entity.Get<SkinnedMeshComponent>().BoneMatrixOffset : 0u;
            bodies[l] = new GpuBody
            {
                FirstVertex = mesh.FirstVertex,
                FirstTriangle = mesh.FirstTriangle,
                TriangleCount = mesh.TriangleCount,
                BoneOffset = bones,
                Gravity = new Vector4(g, scale),
                NormalFirst = mesh.NormalFirst,
                NormalWidth = mesh.NormalWidth,
                NormalHeight = mesh.NormalHeight,
                Generation = _generation[l],
                Params = new Vector4(mesh.NormalStrength, 0, 0, 0)
            };
            if (_contacts[l] is { Count: > 0 } contacts)
            {
                var middle = entity.Get<TransformComponent>().WorldMatrix.GetTranslation();
                for (int c = 0; c < contacts.Count; c++)
                {
                    Vector3 at = Vector3.Transform((contacts[c].At - middle).ToFloat(), inv);
                    bodies[l].Contacts[c * 4] = at.X;
                    bodies[l].Contacts[c * 4 + 1] = at.Y;
                    bodies[l].Contacts[c * 4 + 2] = at.Z;
                    bodies[l].Contacts[c * 4 + 3] = contacts[c].Reach / scale;
                    int id = contacts[c].With.Id + 1; // 0 is nobody
                    bodies[l].ContactWith[c] = id;
                    _touching[id] = contacts[c].With;
                }
            }
            any = true;
        }
        foreach (var contacts in _contacts) contacts?.Clear();
        // Bodies are re-declared every frame they have blood; one that stops being declared stops running.
        for (int l = 0; l < Layers; l++) _bodies[l] = default;

        LastEmits = _emits.Count;
        // Accumulate evaporation tick (1 unit of 255 every DrySeconds/255 ≈ 0.21s -> ~5 Hz, < 0.02 ms GPU!)
        uint dryUnits = 0;
        if (DrySeconds > 0f && _dryLayers.Count > 0)
        {
            _dryAccum += dt * (255f / DrySeconds);
            if (_dryAccum >= 1f)
            {
                dryUnits = (uint)Math.Clamp((int)_dryAccum, 1, 8);
                _dryAccum -= dryUnits;
            }
        }
        if (!Enabled || (!any && _emits.Count == 0 && dryUnits == 0)) { _emits.Clear(); return; }

        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _pipeline);
        DescriptorSet set = _set;
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, &set, 0, null);
        Push push = new()
        {
            Dt = dt,
            BodyBase = (uint)bodyBase,
            EmitBase = region * MaxEmitsPerFrame,
            DripBase = region * MaxDripsPerFrame * 2,
            DripRegion = region,
            DripCapacity = MaxDripsPerFrame,
            RunSpeed = RunSpeed,
            PoolSlope = PoolSlope,
            Trail = TrailDeposit * Full,
            StuckSeconds = StuckSeconds,
            Life = ParcelLife,
            Full = Full,
            Wash = WaterWash * Full
        };

        // The previous frame's step and the fragment shader reads are done with the parcels and the damage texture.
        MemoryBarrier toCompute = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit,
            DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit
        };
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit, PipelineStageFlags.ComputeShaderBit,
            0, 1, &toCompute, 0, null, 0, null);

        bool hadEmits = _emits.Count > 0;
        if (hadEmits)
        {
            var dst = Emits.GetMappedSpan<GpuEmit>().Slice((int)push.EmitBase, _emits.Count);
            for (int i = 0; i < _emits.Count; i++) dst[i] = _emits[i];
            push.Mode = 0;
            push.Count = (uint)_emits.Count;
            vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &push);
            vk.CmdDispatch(cmd, (push.Count + 63) / 64, 1, 1);
            MemoryBarrier emitted = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit };
            vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit, 0, 1, &emitted, 0, null, 0, null);
            _emits.Clear();
        }

        if (any || hadEmits)
        {
            push.Mode = 1;
            push.Count = (uint)(Layers * ParcelsPerBody);
            vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &push);
            vk.CmdDispatch(cmd, (push.Count + 63) / 64, 1, 1);
        }

        if (dryUnits > 0 && _dryLayers.Count > 0)
        {
            if (any)
            {
                MemoryBarrier beforeDry = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit };
                vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit, 0, 1, &beforeDry, 0, null, 0, null);
            }
            push.Mode = 2;
            push.EmitBase = dryUnits;
            uint groups = (uint)((Size * Size + 63) / 64);
            for (int d = 0; d < _dryLayers.Count; d++)
            {
                push.BodyBase = (uint)_dryLayers[d];
                vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &push);
                vk.CmdDispatch(cmd, groups, 1, 1);
            }
        }

        // The g-buffer reads the blood; the host reads the drips after the fence.
        MemoryBarrier toFragment = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.HostReadBit
        };
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.HostBit,
            0, 1, &toFragment, 0, null, 0, null);
        FramesRecorded++;
    }

    public long FramesRecorded { get; private set; }

    /// <summary>Every live parcel (blocking readback; tests and debug only): its body's layer, where it is, pooled or running.</summary>
    public List<(int Layer, uint Triangle, float B1, float B2, bool Pooled, float Volume, byte Fluid)> ReadParcels()
    {
        var list = new List<(int, uint, float, float, bool, float, byte)>();
        if (!_initialized) return list;
        _vulkan.Vk.DeviceWaitIdle(_vulkan.Device);
        ulong bytes = Parcels.Size;
        using var staging = _buffers.CreateBuffer(bytes, BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        CommandBuffer cmd = _buffers.BeginSingleTimeCommands();
        BufferCopy region = new(0, 0, bytes);
        _vulkan.Vk.CmdCopyBuffer(cmd, Parcels.Handle, staging.Handle, 1, &region);
        _buffers.EndSingleTimeCommands(cmd);
        var words = staging.GetMappedSpan<uint>();
        for (int i = 0; i < Layers * ParcelsPerBody; i++)
        {
            int o = i * 12;
            uint body = words[o + 5];
            if (body == 0) continue;
            list.Add(((int)body, words[o], BitConverter.UInt32BitsToSingle(words[o + 1]), BitConverter.UInt32BitsToSingle(words[o + 2]),
                (words[o + 6] & 1u) != 0, BitConverter.UInt32BitsToSingle(words[o + 3]) / Full, (byte)(words[o + 6] >> FluidShift & 15u)));
        }
        return list;
    }

    public void Dispose()
    {
        if (!_initialized) return;
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        vk.DestroyPipeline(device, _pipeline, null);
        vk.DestroyPipelineLayout(device, _pipelineLayout, null);
        vk.DestroyDescriptorPool(device, _pool, null);
        vk.DestroyDescriptorSetLayout(device, _setLayout, null);
        Vertices.Dispose(); Triangles.Dispose(); NormalMaps.Dispose(); Bodies.Dispose(); Parcels.Dispose(); Emits.Dispose(); Drips.Dispose();
        _initialized = false;
    }
}
