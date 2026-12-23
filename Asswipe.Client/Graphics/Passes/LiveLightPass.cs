using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Prototypes.Graphics;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Light bounced near the camera, moving things and all: the grids of <see cref="ProbeClipmap"/>, of which some probes are traced
/// every frame (Assets/Shaders/live_trace.comp). A frame costs the same however far the grids reach. The lighting pass reads the
/// probes (set 0 binding 9) and where the grids are (binding 10).
/// </summary>
public sealed unsafe class LiveLightPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    [Dependency] private KeptLightPass _kept = default!;

    private const int Probes = ProbeClipmap.Levels * ProbeClipmap.PerLevel;
    private const int ProbeBytes = 64, MostJobs = 8192;
    /// <summary>A cell no grid ever gets to (live_trace.comp keeps the cell in the w of a probe).</summary>
    private const float NoCell = 3e7f;

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuLevel
    {
        public Vector4 Origin;
        public int X, Y, Z, Unused;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public int JobsAt, Jobs, Side, Unused;
        public Vector4 Look, Share, Sky, Sun;
    }

    public BounceLightPrototype Rules { get; set; } = new();
    /// <summary>Off: nothing is recorded and the lighting pass does without the grids.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>4 vec4 a probe: L00 (w = validity), L1x, L1y, L1z (w = the cell).</summary>
    public VulkanBuffer Shown { get; private set; } = null!;
    public VulkanBuffer Placed { get; private set; } = null!;
    public ProbeClipmap Grids { get; } = new();
    public long FramesRecorded { get; private set; }
    /// <summary>Probes traced since the start (tests).</summary>
    public long Traced { get; private set; }

    private VulkanBuffer _jobs = null!;
    private bool _forget = true;
    private DescriptorSetLayout _setLayout;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;
    private DescriptorPool _pool;
    private DescriptorSet[] _sets = [];

    public void Initialize(uint framesInFlight)
    {
        uint frames = Math.Max(1u, framesInFlight);
        const BufferUsageFlags usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit;
        Shown = _buffers.CreateBuffer((ulong)Probes * ProbeBytes, usage, MemoryPropertyFlags.DeviceLocalBit);
        Placed = _buffers.CreateBuffer((ulong)(ProbeClipmap.Levels * sizeof(GpuLevel)), usage, MemoryPropertyFlags.DeviceLocalBit);
        _jobs = _buffers.CreateBuffer(frames * MostJobs * sizeof(uint), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        var cmd = _buffers.BeginSingleTimeCommands();
        _vulkan.Vk.CmdFillBuffer(cmd, Placed.Handle, 0, Vk.WholeSize, 0); // spacing 0: the lighting pass skips the grid
        _buffers.EndSingleTimeCommands(cmd);

        CreatePipeline();
        CreateSets(frames);
    }

    /// <summary>Forgets what was traced (another map).</summary>
    public void Clear()
    {
        Grids.Clear();
        _forget = true;
    }

    /// <summary>
    /// Records this frame's share of the probes (outside any rendering pass, after the TLAS build and the kept light, before the
    /// lighting pass). Records nothing when off or when there is no scene to trace.
    /// </summary>
    public void Record(CommandBuffer cmd, uint frameIndex, Vector3 camera, float seconds, in SkyLight sky)
    {
        if (!Enabled || !_ray.HasSceneThisFrame || _ray.Tlas.Handle.Handle == 0) return;
        Grids.Follow(camera);

        int side = Math.Clamp(Rules.LiveDirections, 2, 64);
        int budget = Math.Clamp(Rules.LiveRays / (side * side), 1, MostJobs);
        int at = (int)(frameIndex % (uint)_sets.Length) * MostJobs;
        int taken = Grids.Take(_jobs.GetMappedSpan<uint>().Slice(at, budget));

        // Last frame's lighting pass read the probes; this frame writes them.
        Barrier(cmd, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit | PipelineStageFlags.ComputeShaderBit);
        if (_forget)
        {
            _vulkan.Vk.CmdFillBuffer(cmd, Shown.Handle, 0, Vk.WholeSize, BitConverter.SingleToUInt32Bits(NoCell));
            _forget = false;
        }
        var levels = stackalloc GpuLevel[ProbeClipmap.Levels];
        var share = Vector4.Zero;
        for (int i = 0; i < ProbeClipmap.Levels; i++)
        {
            var first = Grids.Base(i);
            levels[i] = new GpuLevel { Origin = new Vector4(0f, 0f, 0f, ProbeClipmap.Spacing(i)), X = first.X, Y = first.Y, Z = first.Z };
            // A probe goes over to new light in the same time, however long it waits for its turn.
            float wait = seconds * ProbeClipmap.PerLevel / Math.Max(1, ProbeClipmap.Share(i, budget));
            share[i] = 1f - MathF.Exp(-wait / MathF.Max(Rules.Fade, 1e-3f));
        }
        _vulkan.Vk.CmdUpdateBuffer(cmd, Placed.Handle, 0, (ulong)(ProbeClipmap.Levels * sizeof(GpuLevel)), levels);
        Barrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.ComputeShaderBit);

        if (taken > 0)
        {
            var set = _sets[frameIndex % (uint)_sets.Length];
            WriteTlas(set);
            _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, &set, 0, null);
            _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _pipeline);
            Dispatch(cmd, new Push
            {
                JobsAt = at, Jobs = taken, Side = side,
                Look = new Vector4(Rules.Albedo, Rules.Farthest, 0f, 0f),
                Share = share, Sky = new Vector4(sky.Radiance, 0f), Sun = new Vector4(sky.SunShare, 0f),
            }, (uint)taken);
            Traced += taken;
        }
        Barrier(cmd, PipelineStageFlags.TransferBit | PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit);
        FramesRecorded++;
    }

    /// <summary>What a probe shows now. Waits for the graphics card (tests, console).</summary>
    public Vector4[] Read(int level, int place)
    {
        var got = new Vector4[4];
        using var copy = _buffers.CreateBuffer(ProbeBytes, BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        var cmd = _buffers.BeginSingleTimeCommands();
        BufferCopy region = new() { SrcOffset = (ulong)(level * ProbeClipmap.PerLevel + place) * ProbeBytes, Size = ProbeBytes };
        _vulkan.Vk.CmdCopyBuffer(cmd, Shown.Handle, copy.Handle, 1, &region);
        _buffers.EndSingleTimeCommands(cmd);
        copy.GetMappedSpan<Vector4>()[..4].CopyTo(got);
        return got;
    }

    private void Dispatch(CommandBuffer cmd, Push push, uint groups)
    {
        _vulkan.Vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Push), &push);
        _vulkan.Vk.CmdDispatch(cmd, groups, 1, 1);
    }

    private void Barrier(CommandBuffer cmd, PipelineStageFlags from, PipelineStageFlags to)
    {
        const AccessFlags all = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
        MemoryBarrier barrier = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = all, DstAccessMask = all };
        _vulkan.Vk.CmdPipelineBarrier(cmd, from, to, 0, 1, &barrier, 0, null, 0, null);
    }

    private void CreatePipeline()
    {
        var vk = _vulkan.Vk;
        var bindings = new DescriptorSetLayoutBinding[8];
        for (uint i = 0; i < 8; i++)
            bindings[i] = FoxPipelineFactory.Binding(i, i == 0 ? DescriptorType.AccelerationStructureKhr : i == 2 ? DescriptorType.UniformBuffer : DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit);
        _setLayout = FoxPipelineFactory.CreateDescriptorSetLayout(vk, _vulkan.Device, bindings);
        PushConstantRange range = new() { StageFlags = ShaderStageFlags.ComputeBit, Size = (uint)sizeof(Push) };
        var layout = _setLayout;
        PipelineLayoutCreateInfo info = new() { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &layout, PushConstantRangeCount = 1, PPushConstantRanges = &range };
        if (vk.CreatePipelineLayout(_vulkan.Device, &info, null, out _pipelineLayout) != Result.Success) throw new Exception("[LiveLightPass] Failed to create the pipeline layout.");

        using var compiler = new RuntimeShaderCompiler();
        byte[] spirv = compiler.LoadShaderFromFile("Assets/Shaders/live_trace.comp", ShaderKind.ComputeShader);
        fixed (byte* code = spirv)
        {
            ShaderModuleCreateInfo moduleInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)spirv.Length, PCode = (uint*)code };
            if (vk.CreateShaderModule(_vulkan.Device, &moduleInfo, null, out var module) != Result.Success) throw new Exception("[LiveLightPass] Failed to create the shader module.");
            byte* entry = (byte*)Marshal.StringToHGlobalAnsi("main");
            ComputePipelineCreateInfo pipelineInfo = new()
            {
                SType = StructureType.ComputePipelineCreateInfo, Layout = _pipelineLayout,
                Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = entry },
            };
            var result = vk.CreateComputePipelines(_vulkan.Device, default, 1, &pipelineInfo, null, out _pipeline);
            Marshal.FreeHGlobal((IntPtr)entry);
            vk.DestroyShaderModule(_vulkan.Device, module, null);
            if (result != Result.Success) throw new Exception("[LiveLightPass] Failed to create the pipeline.");
        }
    }

    private void CreateSets(uint frames)
    {
        var vk = _vulkan.Vk;
        var sizes = stackalloc DescriptorPoolSize[3];
        sizes[0] = new DescriptorPoolSize { Type = DescriptorType.AccelerationStructureKhr, DescriptorCount = frames };
        sizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = frames * 6 };
        sizes[2] = new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, DescriptorCount = frames };
        DescriptorPoolCreateInfo poolInfo = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = frames, PoolSizeCount = 3, PPoolSizes = sizes };
        if (vk.CreateDescriptorPool(_vulkan.Device, &poolInfo, null, out _pool) != Result.Success) throw new Exception("[LiveLightPass] Failed to create the descriptor pool.");

        _sets = new DescriptorSet[frames];
        var layouts = stackalloc DescriptorSetLayout[(int)frames];
        for (int i = 0; i < frames; i++) layouts[i] = _setLayout;
        DescriptorSetAllocateInfo alloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = frames, PSetLayouts = layouts };
        fixed (DescriptorSet* sets = _sets)
            if (vk.AllocateDescriptorSets(_vulkan.Device, &alloc, sets) != Result.Success) throw new Exception("[LiveLightPass] Failed to allocate the descriptor sets.");

        var infos = stackalloc DescriptorBufferInfo[7];
        infos[0] = new DescriptorBufferInfo { Buffer = _buffers.LightBuffer, Range = _buffers.LightBufferSize };
        infos[1] = new DescriptorBufferInfo { Buffer = _buffers.CountsBuffer, Range = _buffers.CountsBufferSize > 0 ? _buffers.CountsBufferSize : (ulong)sizeof(LightCounts) };
        infos[2] = new DescriptorBufferInfo { Buffer = Shown.Handle, Range = Vk.WholeSize };
        infos[3] = new DescriptorBufferInfo { Buffer = Placed.Handle, Range = Vk.WholeSize };
        infos[4] = new DescriptorBufferInfo { Buffer = _jobs.Handle, Range = Vk.WholeSize };
        infos[5] = new DescriptorBufferInfo { Buffer = _kept.Shown.Handle, Range = Vk.WholeSize };
        infos[6] = new DescriptorBufferInfo { Buffer = _kept.Placed.Handle, Range = Vk.WholeSize };
        var writes = stackalloc WriteDescriptorSet[7];
        foreach (var set in _sets)
        {
            for (int b = 0; b < 7; b++)
                writes[b] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = (uint)(b + 1), DescriptorCount = 1, DescriptorType = b == 1 ? DescriptorType.UniformBuffer : DescriptorType.StorageBuffer, PBufferInfo = &infos[b] };
            vk.UpdateDescriptorSets(_vulkan.Device, 7, writes, 0, null);
        }
    }

    private void WriteTlas(DescriptorSet set)
    {
        var handle = _ray.Tlas.Handle;
        WriteDescriptorSetAccelerationStructureKHR scene = new() { SType = StructureType.WriteDescriptorSetAccelerationStructureKhr, AccelerationStructureCount = 1, PAccelerationStructures = &handle };
        WriteDescriptorSet write = new() { SType = StructureType.WriteDescriptorSet, PNext = &scene, DstSet = set, DescriptorCount = 1, DescriptorType = DescriptorType.AccelerationStructureKhr };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
    }

    public void Dispose()
    {
        var (vk, device) = (_vulkan.Vk, _vulkan.Device);
        if (_pipeline.Handle != 0) vk.DestroyPipeline(device, _pipeline, null);
        if (_pipelineLayout.Handle != 0) vk.DestroyPipelineLayout(device, _pipelineLayout, null);
        if (_pool.Handle != 0) vk.DestroyDescriptorPool(device, _pool, null);
        if (_setLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, _setLayout, null);
        Shown?.Dispose();
        Placed?.Dispose();
        _jobs?.Dispose();
    }
}
