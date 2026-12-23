using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Shared.Prototypes.Graphics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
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
    [Dependency] private KeptLightPass _kept = default!;

    public const int CascadeCount = 4;
    public static readonly (int X, int Y, int Z) BaseDims = (32, 16, 32);
    public const float BaseSpacing = 1f;
    public const int BaseDirections = 4;
    public const float BaseInterval = 1f;

    /// <summary>
    /// Most far-cascade probes (cascades 1 and up) retraced per frame. Far cascades are cached in world space: a probe
    /// is only retraced when a light that reaches it changes, or when the camera's move brings its cell into range.
    /// Those probes wait in a queue (camera moves first) and are worked off at this rate. Cascade 0, the near field,
    /// is retraced every frame.
    /// </summary>
    public int FarProbeBudget { get; set; } = 50;
    /// <summary>Off: nothing is recorded and the lighting pass uses its flat fallback ambient.</summary>
    public bool Enabled { get; set; } = true;
    public BounceLightPrototype Rules { get; set; } = new();
    /// <summary>What the rays of the top cascade find where they miss, and what is left of the sun. Traced again when it changes.</summary>
    public SkyLight Sky { get; private set; } = SkyLight.Plain;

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
    /// <summary>Grid min cell of each cascade (world cells of its spacing).</summary>
    private readonly (int X, int Y, int Z)[] _base = new (int, int, int)[CascadeCount];
    private bool _filled;
    private readonly bool[] _needFull = new bool[CascadeCount];

    // The far cascades' probes that wait for a retrace, as (cascade, storage index), each once at most. Those that show another
    // place's light go first, then the nearest ones.
    private readonly List<(int Cascade, int Probe)> _queue = [];
    private readonly List<(float Distance, int Cascade, int Probe)> _next = [];
    private readonly bool[][] _queued = new bool[CascadeCount][];
    private LightWatch? _lights;
    private double _time;
    private VulkanBuffer _list = null!;

    /// <summary>What a far probe shows: another place's light, what was just traced, or something on its way to it (rc_merge.comp).</summary>
    private const byte Elsewhere = 0, JustTraced = 1, Fades = 2;
    private const int StatesPerCascade = 2048;
    private readonly byte[][] _states = new byte[CascadeCount][];
    private VulkanBuffer _stateBuffer = null!;
    private const int ListCapacity = 1024; // uints per frame region
    private uint _framesInFlight = 1;

    public long FramesRecorded { get; private set; }
    /// <summary>Far probes waiting for a retrace (tests, debug).</summary>
    public int QueuedProbes => _queue.Count;
    /// <summary>Far probes retraced in the last frame / since start (tests, debug).</summary>
    public int LastFarUpdates { get; private set; }
    public long TotalFarUpdates { get; private set; }
    /// <summary>Far probes put in the queue by light changes / camera moves since start (tests, debug).</summary>
    public long LightInvalidations { get; private set; }
    public long MoveInvalidations { get; private set; }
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
        public Vector4 CascadeParams;  // spacing, interval start, end, top
        public int DimX, DimY, DimZ, Directions;
        public int BaseX, BaseY, BaseZ, FirstRay;
        public Vector4 Sky;            // rgb, a = hit albedo
        public int ParentX, ParentY, ParentZ, ParentDirections;
        public int ParentBaseX, ParentBaseY, ParentBaseZ, ParentFirstRay;
        public Vector4 Extra;          // parent spacing, list count or share faded, cascade index, list or state offset
        public Vector4 Sun;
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
        for (int i = 0; i < CascadeCount; i++) (_queued[i], _states[i]) = (new bool[Cascades[i].Probes], new byte[Cascades[i].Probes]);
        _framesInFlight = Math.Max(1u, framesInFlight);
        _list = _buffers.CreateBuffer(_framesInFlight * ListCapacity * sizeof(uint), BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        _stateBuffer = _buffers.CreateBuffer(_framesInFlight * CascadeCount * StatesPerCascade * sizeof(uint), BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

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
            FoxPipelineFactory.Binding(6, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(7, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(8, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(9, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(10, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit));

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
        sizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = n * 9 };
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

        // Bindings 1 .. 10 never change; the TLAS (binding 0) is written every frame it is traced.
        for (int i = 0; i < n; i++)
        {
            DescriptorBufferInfo* infos = stackalloc DescriptorBufferInfo[10];
            infos[0] = new DescriptorBufferInfo { Buffer = _buffers.LightBuffer, Offset = 0, Range = _buffers.LightBufferSize };
            infos[1] = new DescriptorBufferInfo { Buffer = _buffers.CountsBuffer, Offset = 0, Range = _buffers.CountsBufferSize > 0 ? _buffers.CountsBufferSize : (ulong)sizeof(LightCounts) };
            infos[2] = new DescriptorBufferInfo { Buffer = Traced.Handle, Offset = 0, Range = Vk.WholeSize };
            infos[3] = new DescriptorBufferInfo { Buffer = Merged.Handle, Offset = 0, Range = Vk.WholeSize };
            infos[4] = new DescriptorBufferInfo { Buffer = Irradiance.Handle, Offset = 0, Range = Vk.WholeSize };
            infos[5] = new DescriptorBufferInfo { Buffer = Meta.Handle, Offset = 0, Range = Vk.WholeSize };
            infos[6] = new DescriptorBufferInfo { Buffer = _list.Handle, Offset = 0, Range = Vk.WholeSize };
            infos[7] = new DescriptorBufferInfo { Buffer = _stateBuffer.Handle, Offset = 0, Range = Vk.WholeSize };
            infos[8] = new DescriptorBufferInfo { Buffer = _kept.Shown.Handle, Offset = 0, Range = Vk.WholeSize };
            infos[9] = new DescriptorBufferInfo { Buffer = _kept.Placed.Handle, Offset = 0, Range = Vk.WholeSize };
            WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[10];
            for (int b = 0; b < 10; b++)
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
            vk.UpdateDescriptorSets(_vulkan.Device, 10, writes, 0, null);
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

    /// <summary>Grid min cell for a cascade centred on the camera, in whole cells so probes do not swim.</summary>
    public (int X, int Y, int Z) BaseFor(int cascade, Vector3 camera)
    {
        ref readonly Cascade c = ref Cascades[cascade];
        return ((int)MathF.Floor(camera.X / c.Spacing) - c.X / 2, (int)MathF.Floor(camera.Y / c.Spacing) - c.Y / 2, (int)MathF.Floor(camera.Z / c.Spacing) - c.Z / 2);
    }

    /// <summary>World centre of a far cascade's probe at a storage index (toroidal), for the current base.</summary>
    private Vector3 ProbeCentre(int cascade, int probe)
    {
        ref readonly Cascade c = ref Cascades[cascade];
        var b = _base[cascade];
        int sx = probe % c.X, sy = (probe / c.X) % c.Y, sz = probe / (c.X * c.Y);
        int gx = b.X + PositiveMod(sx - b.X, c.X), gy = b.Y + PositiveMod(sy - b.Y, c.Y), gz = b.Z + PositiveMod(sz - b.Z, c.Z);
        return (new Vector3(gx, gy, gz) + new Vector3(0.5f)) * c.Spacing;
    }

    private static int PositiveMod(int a, int m) => ((a % m) + m) % m;

    private void Enqueue(int cascade, int probe)
    {
        if (_queued[cascade][probe]) return;
        _queued[cascade][probe] = true;
        _queue.Add((cascade, probe));
    }

    /// <summary>Moves the far cascades with the camera: cells that come into range are queued (they hold another place's light).</summary>
    private void Scroll(Vector3 camera)
    {
        for (int i = 1; i < CascadeCount; i++)
        {
            var old = _base[i];
            var now = BaseFor(i, camera);
            if (now == old) continue;
            _base[i] = now;
            ref readonly Cascade c = ref Cascades[i];
            if (Math.Abs(now.X - old.X) >= c.X || Math.Abs(now.Y - old.Y) >= c.Y || Math.Abs(now.Z - old.Z) >= c.Z)
            {
                // A jump past the whole grid (teleport, new map): nothing cached is usable, retrace it whole now.
                _needFull[i] = true;
                continue;
            }
            for (int p = 0; p < c.Probes; p++)
            {
                Vector3 centre = ProbeCentre(i, p) / c.Spacing - new Vector3(0.5f);
                int gx = (int)MathF.Round(centre.X), gy = (int)MathF.Round(centre.Y), gz = (int)MathF.Round(centre.Z);
                bool wasInRange = gx >= old.X && gx < old.X + c.X && gy >= old.Y && gy < old.Y + c.Y && gz >= old.Z && gz < old.Z + c.Z;
                if (wasInRange) continue;
                _states[i][p] = Elsewhere;
                Enqueue(i, p);
                MoveInvalidations++;
            }
        }
    }

    /// <summary>Queues the far probes a changed, added or removed light can reach (all of them for a directional light).</summary>
    private void DetectLightChanges(IReadOnlyList<LightKey> lights)
    {
        _lights ??= new LightWatch(0f, Rules.SunStep);
        _lights.Look(lights, _time);
        foreach (var light in _lights.Changed) LightInvalidations += light.Everywhere ? Queue(null, 0f) : Queue(light.At, light.Range);
    }

    /// <summary>Queues the far probes that see something within a distance of a place, or all of them.</summary>
    private int Queue(Vector3? at, float reach)
    {
        int before = _queue.Count;
        for (int i = 1; i < CascadeCount; i++)
        {
            float far = reach + Cascades[i].End; // a probe sees a lit surface up to its interval's end
            for (int p = 0; p < Cascades[i].Probes; p++)
                if (!_queued[i][p] && (at is not { } place || Vector3.DistanceSquared(ProbeCentre(i, p), place) <= far * far)) Enqueue(i, p);
        }
        return _queue.Count - before;
    }

    /// <summary>Something was built or broken: what sees the place is traced again.</summary>
    public void Disturb(Vector3 at)
    {
        if (_filled) Queue(at, 1f);
    }

    /// <summary>Only the top cascade sees the sky.</summary>
    private void LookUp(in SkyLight sky)
    {
        if (!sky.Differs(Sky, Rules.SkyStep)) return;
        Sky = sky;
        for (int p = 0; p < Cascades[CascadeCount - 1].Probes; p++) Enqueue(CascadeCount - 1, p);
    }

    /// <summary>Takes the next probes off the queue.</summary>
    private void TakeNext(int budget, Vector3 camera)
    {
        _next.Clear();
        foreach (var (cascade, probe) in _queue)
            _next.Add((_states[cascade][probe] == Elsewhere ? -1f : Vector3.DistanceSquared(ProbeCentre(cascade, probe), camera), cascade, probe));
        if (_next.Count > budget)
        {
            _next.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            _next.RemoveRange(budget, _next.Count - budget);
        }
        foreach (var (_, cascade, probe) in _next) _queued[cascade][probe] = false;
        _queue.RemoveAll(q => !_queued[q.Cascade][q.Probe]);
    }

    /// <summary>
    /// Records this frame's cascade work (outside any rendering pass, after the TLAS build, before the lighting pass).
    /// Returns false (and records nothing) when off or there is no scene to trace.
    /// </summary>
    public bool Record(CommandBuffer cmd, uint frameIndex, Vector3 camera, float seconds, IReadOnlyList<LightKey> lights, in SkyLight sky)
    {
        if (!_initialized || !Enabled || _ray.Tlas == null || _ray.Tlas.Handle.Handle == 0 || !_ray.HasSceneThisFrame) return false;
        var vk = _vulkan.Vk;
        uint region = frameIndex % _framesInFlight;
        _time += seconds;
        // What was traced last frame is on its way now.
        foreach (var states in _states)
            for (int p = 0; p < states.Length; p++) if (states[p] == JustTraced) states[p] = Fades;
        DescriptorSet set = _sets[frameIndex % (uint)_sets.Length];
        WriteTlas(set);

        // Last frame's lighting pass read the irradiance probes; this frame rewrites them.
        Barrier(cmd, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
            PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, &set, 0, null);
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _trace);

        _base[0] = BaseFor(0, camera);
        if (!_filled)
        {
            // First frame: every far cascade is traced whole, so there is something to merge with.
            for (int i = 1; i < CascadeCount; i++) _base[i] = BaseFor(i, camera);
            Sky = sky;
            for (int i = CascadeCount - 1; i >= 1; i--)
            {
                Dispatch(cmd, i, 0, 0);
                Array.Fill(_states[i], JustTraced);
            }
            DetectLightChanges(lights);
            _queue.Clear();
            foreach (var q in _queued) Array.Clear(q);
            _filled = true;
        }
        else
        {
            Scroll(camera);
            DetectLightChanges(lights);
            LookUp(sky);
            for (int i = CascadeCount - 1; i >= 1; i--)
            {
                if (!_needFull[i]) continue;
                _needFull[i] = false;
                Dispatch(cmd, i, 0, 0);
                // Whatever this cascade had queued is fresh now.
                int whole = i;
                _queue.RemoveAll(q => q.Cascade == whole);
                Array.Clear(_queued[i]);
                Array.Fill(_states[i], JustTraced);
            }
            // Work off the queue: at most FarProbeBudget probes, grouped into one dispatch per cascade.
            Span<uint> list = _list.GetMappedSpan<uint>().Slice((int)(region * ListCapacity), ListCapacity);
            Span<int> counts = stackalloc int[CascadeCount];
            Span<int> offsets = stackalloc int[CascadeCount];
            int budget = Math.Clamp(FarProbeBudget, 0, ListCapacity / (CascadeCount - 1));
            int per = budget; // each cascade gets its own slice of the list
            for (int i = 1; i < CascadeCount; i++) offsets[i] = (i - 1) * per;
            TakeNext(budget, camera);
            foreach (var (_, c, probe) in _next)
            {
                list[offsets[c] + counts[c]++] = (uint)probe;
                _states[c][probe] = _states[c][probe] == Elsewhere ? JustTraced : Fades;
            }
            int taken = _next.Count;
            for (int i = CascadeCount - 1; i >= 1; i--)
                if (counts[i] > 0) Dispatch(cmd, i, counts[i], (int)(region * ListCapacity) + offsets[i]);
            LastFarUpdates = taken;
            TotalFarUpdates += taken;
        }

        // Cascade 0, the near field: every probe, every frame.
        Dispatch(cmd, 0, 0, 0);
        Barrier(cmd, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);

        int stateRegion = (int)region * CascadeCount * StatesPerCascade;
        var shown = _stateBuffer.GetMappedSpan<uint>().Slice(stateRegion, CascadeCount * StatesPerCascade);
        for (int i = 1; i < CascadeCount; i++)
            for (int p = 0; p < _states[i].Length; p++) shown[i * StatesPerCascade + p] = _states[i][p];
        float fade = 1f - MathF.Exp(-seconds / MathF.Max(Rules.Fade, 1e-3f));

        // 2. Merge top-down: each cascade reads its parent's merged rays.
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _merge);
        for (int i = CascadeCount - 1; i >= 0; i--)
        {
            Push p = MakePush(i, fade, stateRegion);
            vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &p);
            vk.CmdDispatch(cmd, (Cascades[i].Rays + 63) / 64, 1, 1);
            Barrier(cmd, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
        }

        // 3. Cascade 0 -> L1 SH irradiance probes.
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _irradiance);
        Push p0 = MakePush(0, 0, 0);
        vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &p0);
        vk.CmdDispatch(cmd, (uint)(Cascades[0].Probes + 63) / 64, 1, 1);

        Barrier(cmd, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.FragmentShaderBit, AccessFlags.ShaderReadBit);
        FramesRecorded++;
        return true;
    }

    /// <summary>Traces cascade <paramref name="i"/>: every probe (<paramref name="listCount"/> 0) or the listed ones.</summary>
    private void Dispatch(CommandBuffer cmd, int i, int listCount, int listOffset)
    {
        Push p = MakePush(i, listCount, listOffset);
        _vulkan.Vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &p);
        uint rays = listCount > 0 ? (uint)(listCount * Cascades[i].Directions * Cascades[i].Directions) : Cascades[i].Rays;
        _vulkan.Vk.CmdDispatch(cmd, (rays + 63) / 64, 1, 1);
    }

    private Push MakePush(int i, float listCount, int listOffset)
    {
        ref readonly Cascade c = ref Cascades[i];
        bool top = i == CascadeCount - 1;
        int parent = top ? i : i + 1;
        ref readonly Cascade pc = ref Cascades[parent];
        var b = _base[i];
        var pb = _base[parent];
        return new Push
        {
            CascadeParams = new Vector4(c.Spacing, c.Start, c.End, top ? 1f : 0f),
            DimX = c.X,
            DimY = c.Y,
            DimZ = c.Z,
            Directions = c.Directions,
            BaseX = b.X,
            BaseY = b.Y,
            BaseZ = b.Z,
            FirstRay = (int)c.FirstRay,
            Sky = new Vector4(Sky.Radiance, Rules.Albedo),
            ParentX = pc.X,
            ParentY = pc.Y,
            ParentZ = pc.Z,
            ParentDirections = pc.Directions,
            ParentBaseX = pb.X,
            ParentBaseY = pb.Y,
            ParentBaseZ = pb.Z,
            ParentFirstRay = (int)pc.FirstRay,
            Extra = new Vector4(pc.Spacing, listCount, i, listOffset),
            Sun = new Vector4(Sky.SunShare, 0f)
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
        _list?.Dispose();
        _stateBuffer?.Dispose();
        _initialized = false;
    }
}
