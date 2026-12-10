using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Ambient lighting from world-space 3D radiance cascades, traced with ray queries against the scene TLAS.
/// <para>
/// Cascade 0 is a camera-centred grid of <see cref="BaseDims"/> probes, <see cref="BaseSpacing"/> m apart, each casting
/// <see cref="BaseDirections"/> x <see cref="BaseDirections"/> rays (octahedral) over [0, <see cref="BaseInterval"/>].
/// Every cascade above has half the probes per axis (1/8 the probes), twice the directions per side (4x the rays) and
/// an interval 4x as long that starts where the one below ends, so each cascade costs about the same and the whole
/// stack reaches <see cref="BaseInterval"/> * (4^n - 1) / 3 m. The top cascade adds the sky on a miss.
/// </para>
/// <para>
/// Per frame: retrace <see cref="CascadesPerFrame"/> cascades round-robin (rc_trace.comp), merge every cascade top-down
/// (rc_merge.comp: a ray that reached the end of its interval continues with the parent's rays in the same direction,
/// interpolated between parent probes), and project cascade 0 onto L1 SH irradiance probes (rc_irradiance.comp). The
/// lighting pass reads those probes (set 0 binding 9) and the grid placement (binding 10).
/// </para>
/// </summary>
public sealed unsafe class RadianceCascadesPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;

    public const int CascadeCount = 4;
    public static readonly (int X, int Y, int Z) BaseDims = (32, 16, 32);
    public const float BaseSpacing = 1f;
    public const int BaseDirections = 4;
    public const float BaseInterval = 1f;

    /// <summary>Cascades retraced per frame (round-robin). Merge and irradiance run every frame regardless.</summary>
    public int CascadesPerFrame { get; set; } = 1;
    /// <summary>Off: nothing is recorded and the lighting pass uses its flat fallback ambient.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Radiance of the sky, added by the top cascade where its rays miss.</summary>
    public Vector3 SkyRadiance { get; set; } = new(0.45f, 0.55f, 0.75f);
    /// <summary>Albedo assumed where a cascade ray hits (the TLAS carries no material).</summary>
    public float HitAlbedo { get; set; } = 0.5f;

    public VulkanBuffer Traced { get; private set; } = null!;
    public VulkanBuffer Merged { get; private set; } = null!;
    /// <summary>4 vec4 per cascade-0 probe: L00 (w = validity), L1x, L1y, L1z.</summary>
    public VulkanBuffer Irradiance { get; private set; } = null!;
    /// <summary>vec4 origin (min corner) + spacing, ivec4 dims: where the irradiance probes sit.</summary>
    public VulkanBuffer Meta { get; private set; } = null!;

    public readonly struct Cascade
    {
        public readonly int X, Y, Z, Directions;
        public readonly float Spacing, Start, End;
        public readonly uint FirstRay;
        public Cascade(int x, int y, int z, int n, float spacing, float start, float end, uint firstRay)
        { X = x; Y = y; Z = z; Directions = n; Spacing = spacing; Start = start; End = end; FirstRay = firstRay; }
        public int Probes => X * Y * Z;
        public uint Rays => (uint)(Probes * Directions * Directions);
    }

    public Cascade[] Cascades { get; } = new Cascade[CascadeCount];
    /// <summary>Grid min corner of each cascade when it was last traced (merge must use these, not this frame's).</summary>
    private readonly Vector3[] _tracedOrigin = new Vector3[CascadeCount];
    private readonly bool[] _everTraced = new bool[CascadeCount];
    private int _nextCascade = CascadeCount - 1; // top first, so lower cascades have something to merge with
    public long FramesRecorded { get; private set; }
    public uint TotalRays { get; private set; }

    private DescriptorSetLayout _setLayout;
    private PipelineLayout _pipelineLayout;
    private Pipeline _trace, _merge, _irradiance;
    private DescriptorPool _pool;
    private DescriptorSet[] _sets = Array.Empty<DescriptorSet>();
    private bool _initialized;

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public Vector4 OriginSpacing;
        public int DimX, DimY, DimZ, Directions;
        public Vector4 Interval;
        public Vector4 Sky;
        public Vector4 ParentOriginSpacing;
        public int ParentX, ParentY, ParentZ, ParentDirections;
        public int FirstRay, ParentFirstRay, CascadeIndex, Pad;
    }

    public void Initialize(uint framesInFlight)
    {
        uint first = 0;
        for (int i = 0; i < CascadeCount; i++)
        {
            int div = 1 << i;
            float start = BaseInterval * (MathF.Pow(4, i) - 1f) / 3f;
            float end = BaseInterval * (MathF.Pow(4, i + 1) - 1f) / 3f;
            Cascades[i] = new Cascade(Math.Max(1, BaseDims.X / div), Math.Max(1, BaseDims.Y / div), Math.Max(1, BaseDims.Z / div),
                BaseDirections << i, BaseSpacing * div, start, end, first);
            first += Cascades[i].Rays;
        }
        TotalRays = first;

        ulong rayBytes = TotalRays * 16ul;
        Traced = _buffers.CreateBuffer(rayBytes, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit);
        Merged = _buffers.CreateBuffer(rayBytes, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit);
        // Host visible so tests and debug views can read the probes back; it is small (1 MB).
        Irradiance = _buffers.CreateBuffer((ulong)Cascades[0].Probes * 64ul, BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        Meta = _buffers.CreateBuffer(32, BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        Irradiance.GetMappedSpan<byte>().Clear();
        Meta.GetMappedSpan<byte>().Clear(); // dims 0: the lighting pass treats every pixel as outside the volume

        CreatePipelines();
        AllocateSets(framesInFlight);

        // Fresh buffers hold garbage: clear the ray buffers once (visibility 0 = black, terminated).
        CommandBuffer cmd = _buffers.BeginSingleTimeCommands();
        _vulkan.Vk.CmdFillBuffer(cmd, Traced.Handle, 0, Vk.WholeSize, 0);
        _vulkan.Vk.CmdFillBuffer(cmd, Merged.Handle, 0, Vk.WholeSize, 0);
        _buffers.EndSingleTimeCommands(cmd);
        _initialized = true;
    }

    private void CreatePipelines()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        _setLayout = FoxPipelineFactory.CreateDescriptorSetLayout(vk, device,
            FoxPipelineFactory.Binding(0, DescriptorType.AccelerationStructureKhr, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(1, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(2, DescriptorType.UniformBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(3, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(4, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(5, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(6, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit));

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
            throw new Exception("[RadianceCascadesPass] Failed to create the pipeline layout.");

        using var compiler = new RuntimeShaderCompiler();
        _trace = CreatePipeline(compiler.LoadShaderFromFile("Assets/Shaders/rc_trace.comp", ShaderKind.ComputeShader));
        _merge = CreatePipeline(compiler.LoadShaderFromFile("Assets/Shaders/rc_merge.comp", ShaderKind.ComputeShader));
        _irradiance = CreatePipeline(compiler.LoadShaderFromFile("Assets/Shaders/rc_irradiance.comp", ShaderKind.ComputeShader));
    }

    private Pipeline CreatePipeline(byte[] spirv)
    {
        var vk = _vulkan.Vk;
        fixed (byte* code = spirv)
        {
            ShaderModuleCreateInfo moduleInfo = new()
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)spirv.Length,
                PCode = (uint*)code
            };
            if (vk.CreateShaderModule(_vulkan.Device, &moduleInfo, null, out ShaderModule module) != Result.Success)
                throw new Exception("[RadianceCascadesPass] Failed to create a shader module.");

            byte* entry = (byte*)Marshal.StringToHGlobalAnsi("main");
            ComputePipelineCreateInfo pipelineInfo = new()
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = module,
                    PName = entry
                },
                Layout = _pipelineLayout
            };
            Result result = vk.CreateComputePipelines(_vulkan.Device, default, 1, &pipelineInfo, null, out Pipeline pipeline);
            Marshal.FreeHGlobal((IntPtr)entry);
            vk.DestroyShaderModule(_vulkan.Device, module, null);
            if (result != Result.Success) throw new Exception("[RadianceCascadesPass] Failed to create a compute pipeline.");
            return pipeline;
        }
    }

    private void AllocateSets(uint framesInFlight)
    {
        var vk = _vulkan.Vk;
        uint n = Math.Max(1u, framesInFlight);
        DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[3];
        sizes[0] = new DescriptorPoolSize { Type = DescriptorType.AccelerationStructureKhr, DescriptorCount = n };
        sizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = n * 5 };
        sizes[2] = new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, DescriptorCount = n };
        DescriptorPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = n,
            PoolSizeCount = 3,
            PPoolSizes = sizes
        };
        if (vk.CreateDescriptorPool(_vulkan.Device, &poolInfo, null, out _pool) != Result.Success)
            throw new Exception("[RadianceCascadesPass] Failed to create the descriptor pool.");

        _sets = new DescriptorSet[n];
        var layouts = stackalloc DescriptorSetLayout[(int)n];
        for (int i = 0; i < n; i++) layouts[i] = _setLayout;
        DescriptorSetAllocateInfo alloc = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _pool,
            DescriptorSetCount = n,
            PSetLayouts = layouts
        };
        fixed (DescriptorSet* sets = _sets)
            if (vk.AllocateDescriptorSets(_vulkan.Device, &alloc, sets) != Result.Success)
                throw new Exception("[RadianceCascadesPass] Failed to allocate descriptor sets.");

        // Bindings 1 .. 6 never change; the TLAS (binding 0) is written every frame it is traced.
        for (int i = 0; i < n; i++)
        {
            DescriptorBufferInfo* infos = stackalloc DescriptorBufferInfo[6];
            infos[0] = new DescriptorBufferInfo { Buffer = _buffers.LightBuffer, Offset = 0, Range = _buffers.LightBufferSize };
            infos[1] = new DescriptorBufferInfo { Buffer = _buffers.CountsBuffer, Offset = 0, Range = _buffers.CountsBufferSize > 0 ? _buffers.CountsBufferSize : (ulong)sizeof(LightCounts) };
            infos[2] = new DescriptorBufferInfo { Buffer = Traced.Handle, Offset = 0, Range = Vk.WholeSize };
            infos[3] = new DescriptorBufferInfo { Buffer = Merged.Handle, Offset = 0, Range = Vk.WholeSize };
            infos[4] = new DescriptorBufferInfo { Buffer = Irradiance.Handle, Offset = 0, Range = Vk.WholeSize };
            infos[5] = new DescriptorBufferInfo { Buffer = Meta.Handle, Offset = 0, Range = Vk.WholeSize };
            WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[6];
            for (int b = 0; b < 6; b++)
            {
                writes[b] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _sets[i],
                    DstBinding = (uint)(b + 1),
                    DescriptorCount = 1,
                    DescriptorType = b == 1 ? DescriptorType.UniformBuffer : DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[b]
                };
            }
            vk.UpdateDescriptorSets(_vulkan.Device, 6, writes, 0, null);
        }
    }

    private void WriteTlas(DescriptorSet set)
    {
        AccelerationStructureKHR handle = _ray.Tlas.Handle;
        WriteDescriptorSetAccelerationStructureKHR accel = new()
        {
            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
            AccelerationStructureCount = 1,
            PAccelerationStructures = &handle
        };
        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            PNext = &accel,
            DstSet = set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr
        };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
    }

    /// <summary>Grid min corner for a cascade centred on the camera, snapped to its spacing so probes do not swim.</summary>
    public Vector3 OriginFor(int cascade, Vector3 camera)
    {
        ref readonly Cascade c = ref Cascades[cascade];
        Vector3 snapped = new(MathF.Floor(camera.X / c.Spacing), MathF.Floor(camera.Y / c.Spacing), MathF.Floor(camera.Z / c.Spacing));
        return snapped * c.Spacing - new Vector3(c.X, c.Y, c.Z) * (c.Spacing * 0.5f);
    }

    /// <summary>
    /// Records this frame's cascade work (outside any rendering pass, after the TLAS build, before the lighting pass).
    /// Returns false (and records nothing) when off or there is no scene to trace.
    /// </summary>
    public bool Record(CommandBuffer cmd, uint frameIndex, Vector3 camera)
    {
        if (!_initialized || !Enabled || _ray.Tlas == null || _ray.Tlas.Handle.Handle == 0) return false;
        var vk = _vulkan.Vk;
        DescriptorSet set = _sets[frameIndex % (uint)_sets.Length];
        WriteTlas(set);

        // Last frame's lighting pass read the irradiance probes; this frame rewrites them.
        Barrier(cmd, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
            PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);

        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, &set, 0, null);

        // 1. Trace: never-traced cascades first, then round-robin.
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _trace);
        // The first frame traces every cascade, so lower cascades never merge with an empty parent.
        bool first = Array.IndexOf(_everTraced, false) >= 0;
        int toTrace = first ? CascadeCount : Math.Clamp(CascadesPerFrame, 1, CascadeCount);
        for (int k = 0; k < toTrace; k++)
        {
            int i;
            if (first) i = CascadeCount - 1 - k;
            else { i = _nextCascade; _nextCascade = (_nextCascade + CascadeCount - 1) % CascadeCount; }
            _tracedOrigin[i] = OriginFor(i, camera);
            _everTraced[i] = true;
            Push p = MakePush(i);
            vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &p);
            vk.CmdDispatch(cmd, (Cascades[i].Rays + 63) / 64, 1, 1);
        }
        Barrier(cmd, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);

        // 2. Merge top-down: each cascade reads its parent's merged rays.
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _merge);
        for (int i = CascadeCount - 1; i >= 0; i--)
        {
            Push p = MakePush(i);
            vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &p);
            vk.CmdDispatch(cmd, (Cascades[i].Rays + 63) / 64, 1, 1);
            Barrier(cmd, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
        }

        // 3. Cascade 0 -> L1 SH irradiance probes.
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _irradiance);
        Push p0 = MakePush(0);
        vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &p0);
        vk.CmdDispatch(cmd, (uint)(Cascades[0].Probes + 63) / 64, 1, 1);

        Barrier(cmd, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.FragmentShaderBit, AccessFlags.ShaderReadBit);
        FramesRecorded++;
        return true;
    }

    private Push MakePush(int i)
    {
        ref readonly Cascade c = ref Cascades[i];
        bool top = i == CascadeCount - 1;
        int parent = top ? i : i + 1;
        ref readonly Cascade pc = ref Cascades[parent];
        return new Push
        {
            OriginSpacing = new Vector4(_tracedOrigin[i], c.Spacing),
            DimX = c.X, DimY = c.Y, DimZ = c.Z, Directions = c.Directions,
            Interval = new Vector4(c.Start, c.End, top ? 1f : 0f, HitAlbedo),
            Sky = new Vector4(SkyRadiance, 0f),
            ParentOriginSpacing = new Vector4(_tracedOrigin[parent], pc.Spacing),
            ParentX = pc.X, ParentY = pc.Y, ParentZ = pc.Z, ParentDirections = pc.Directions,
            FirstRay = (int)c.FirstRay, ParentFirstRay = (int)pc.FirstRay, CascadeIndex = i
        };
    }

    private void Barrier(CommandBuffer cmd, PipelineStageFlags src, AccessFlags srcAccess, PipelineStageFlags dst, AccessFlags dstAccess)
    {
        MemoryBarrier barrier = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess };
        _vulkan.Vk.CmdPipelineBarrier(cmd, src, dst, 0, 1, &barrier, 0, null, 0, null);
    }

    public void Dispose()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        if (_trace.Handle != 0) vk.DestroyPipeline(device, _trace, null);
        if (_merge.Handle != 0) vk.DestroyPipeline(device, _merge, null);
        if (_irradiance.Handle != 0) vk.DestroyPipeline(device, _irradiance, null);
        if (_pipelineLayout.Handle != 0) vk.DestroyPipelineLayout(device, _pipelineLayout, null);
        if (_pool.Handle != 0) vk.DestroyDescriptorPool(device, _pool, null);
        if (_setLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, _setLayout, null);
        Traced?.Dispose();
        Merged?.Dispose();
        Irradiance?.Dispose();
        Meta?.Dispose();
        _initialized = false;
    }
}
