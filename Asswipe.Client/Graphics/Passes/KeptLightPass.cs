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
/// Bounced light that is kept for whole spaces: a <see cref="ProbeBlock"/> for each of the last few the camera was in, traced a few
/// probes at a time (Assets/Shaders/probe_trace.comp) and again only where something changed. The lighting pass uses it past the
/// reach of the fine live probes, and their rays take it from what they hit (Assets/Shaders/probes.glsl). It doesn't hold the sky's
/// light but how much of the sky each probe sees, so dusk needs no rays.
/// </summary>
public sealed unsafe class KeptLightPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;

    /// <summary>The numbers in probes.glsl: blocks, and the first w of a probe that has nothing yet.</summary>
    public const int Blocks = 4;
    public const float New = -2f;
    public const int MostProbes = 65536;
    private const int ProbeBytes = 64, MostJobs = 1024, MostLights = 256, Region = MostJobs + MostLights;
    /// <summary>In this many fades hardly anything is left of what was.</summary>
    private const float FadesOut = 6f;

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuBlock
    {
        public Vector4 Origin;
        public int X, Y, Z, First;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public int Stage, JobsAt, LightsAt, Lights;
        public int Block, Side, Unused0, Unused1;
        public Vector4 Look, Sun;
    }

    private sealed class Slot
    {
        public object? Owner;
        public ProbeBlock? Block;
        public LightWatch Watch = null!;
        public double UsedAt;
        /// <summary>Seconds it still fades.</summary>
        public float Fades;
        public bool Fresh;
    }

    public BounceLightPrototype Rules { get; set; } = new();
    public bool Enabled { get; set; } = true;
    /// <summary>4 vec4 a probe: L00, L1x, L1y, L1z of the light, and of the share of the sky in the w.</summary>
    public VulkanBuffer Shown { get; private set; } = null!;
    public VulkanBuffer Placed { get; private set; } = null!;
    public ProbeBlock? Current => _current?.Block;
    /// <summary>Probes traced since the start (tests, console).</summary>
    public long Traced { get; private set; }

    private readonly Slot[] _slots = [new(), new(), new(), new()];
    private Slot? _current;
    private VulkanBuffer _traced = null!, _jobs = null!;
    private DescriptorSetLayout _setLayout;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;
    private DescriptorPool _pool;
    private DescriptorSet[] _sets = [];
    private double _time;

    public void Initialize(uint framesInFlight)
    {
        uint frames = Math.Max(1u, framesInFlight);
        const BufferUsageFlags usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit;
        Shown = _buffers.CreateBuffer((ulong)Blocks * MostProbes * ProbeBytes, usage, MemoryPropertyFlags.DeviceLocalBit);
        _traced = _buffers.CreateBuffer((ulong)Blocks * MostProbes * ProbeBytes, usage, MemoryPropertyFlags.DeviceLocalBit);
        Placed = _buffers.CreateBuffer((ulong)(16 + Blocks * sizeof(GpuBlock)), usage, MemoryPropertyFlags.DeviceLocalBit);
        _jobs = _buffers.CreateBuffer(frames * Region * sizeof(uint), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        var cmd = _buffers.BeginSingleTimeCommands();
        uint nothing = BitConverter.SingleToUInt32Bits(New);
        _vulkan.Vk.CmdFillBuffer(cmd, Shown.Handle, 0, Vk.WholeSize, nothing);
        _vulkan.Vk.CmdFillBuffer(cmd, _traced.Handle, 0, Vk.WholeSize, nothing);
        _vulkan.Vk.CmdFillBuffer(cmd, Placed.Handle, 0, Vk.WholeSize, 0);
        _buffers.EndSingleTimeCommands(cmd);

        CreatePipeline();
        CreateSets(frames);
    }

    /// <summary>Goes to the block of a space. Makes one when it has none that is big enough.</summary>
    public void Enter(object space, Vector3 min, Vector3 max)
    {
        var slot = Array.Find(_slots, s => Equals(s.Owner, space));
        if (slot?.Block?.Holds(min, max) != true)
        {
            slot ??= _slots.MinBy(s => s.Owner == null ? double.NegativeInfinity : s.UsedAt)!;
            slot.Owner = space;
            slot.Block = ProbeBlock.Around(min, max, Rules.Spacing, MostProbes, Rules.Bounces);
            slot.Watch = new LightWatch(Rules.SteadyAfter, Rules.SunStep);
            slot.Fresh = true;
        }
        _current = slot;
    }

    /// <summary>The camera is nowhere that keeps light.</summary>
    public void Leave() => _current = null;

    /// <summary>Forgets every space (another map).</summary>
    public void Clear()
    {
        foreach (var slot in _slots) (slot.Owner, slot.Block) = (null, null);
        _current = null;
    }

    /// <summary>Something was built or broken.</summary>
    public void Disturb(Vector3 at) => _current?.Block?.Disturb(at, Rules.Reach);

    /// <summary>Records this frame's share of the work, before the live probes and the lighting pass, which read it.</summary>
    public void Record(CommandBuffer cmd, uint frameIndex, Vector3 camera, float seconds, IReadOnlyList<LightKey> lights, in SkyLight sky, bool openSky)
    {
        _time += seconds;
        Barrier(cmd, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit | PipelineStageFlags.ComputeShaderBit);
        Place(cmd, sky, openSky);
        if (Enabled && _ray.HasSceneThisFrame && _ray.Tlas.Handle.Handle != 0 && _current is { Block: { } block } slot)
        {
            slot.UsedAt = _time;
            Work(cmd, frameIndex, camera, seconds, slot, block, lights, sky);
        }
        Barrier(cmd, PipelineStageFlags.TransferBit | PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit);
    }

    /// <summary>What a probe of the current block shows now. Waits for the graphics card (tests, console).</summary>
    public Vector4[] Read(int probe)
    {
        var got = new Vector4[4];
        if (_current == null) return got;
        using var copy = _buffers.CreateBuffer(ProbeBytes, BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        var cmd = _buffers.BeginSingleTimeCommands();
        BufferCopy region = new() { SrcOffset = (ulong)(Array.IndexOf(_slots, _current) * MostProbes + probe) * ProbeBytes, Size = ProbeBytes };
        _vulkan.Vk.CmdCopyBuffer(cmd, Shown.Handle, copy.Handle, 1, &region);
        _buffers.EndSingleTimeCommands(cmd);
        copy.GetMappedSpan<Vector4>()[..4].CopyTo(got);
        return got;
    }

    private void Place(CommandBuffer cmd, in SkyLight sky, bool openSky)
    {
        byte* data = stackalloc byte[16 + Blocks * sizeof(GpuBlock)];
        *(Vector4*)data = new Vector4(sky.Radiance, openSky ? 1f : 0f);
        var blocks = (GpuBlock*)(data + 16);
        for (int i = 0; i < Blocks; i++)
        {
            var block = Enabled ? _slots[i].Block : null;
            blocks[i] = block == null ? default : new GpuBlock { Origin = new Vector4(block.Origin, block.Spacing), X = block.Dims.X, Y = block.Dims.Y, Z = block.Dims.Z, First = i * MostProbes };
            if (block == null || !_slots[i].Fresh) continue;
            _slots[i].Fresh = false;
            uint nothing = BitConverter.SingleToUInt32Bits(New);
            _vulkan.Vk.CmdFillBuffer(cmd, Shown.Handle, (ulong)i * MostProbes * ProbeBytes, MostProbes * ProbeBytes, nothing);
            _vulkan.Vk.CmdFillBuffer(cmd, _traced.Handle, (ulong)i * MostProbes * ProbeBytes, MostProbes * ProbeBytes, nothing);
        }
        _vulkan.Vk.CmdUpdateBuffer(cmd, Placed.Handle, 0, (ulong)(16 + Blocks * sizeof(GpuBlock)), data);
        Barrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.ComputeShaderBit);
    }

    private void Work(CommandBuffer cmd, uint frameIndex, Vector3 camera, float seconds, Slot slot, ProbeBlock block, IReadOnlyList<LightKey> lights, in SkyLight sky)
    {
        slot.Watch.Look(lights, _time);
        foreach (var light in slot.Watch.Changed)
            if (light.Everywhere) block.DisturbAll();
            else block.Disturb(light.At, light.Range + Rules.Reach);

        int at = (int)(frameIndex % (uint)_sets.Length) * Region;
        var jobs = _jobs.GetMappedSpan<uint>().Slice(at, Region);
        int taken = block.Take(camera, jobs[..Math.Clamp(Rules.RaysPerFrame / (Rules.Directions * Rules.Directions), 1, MostJobs)]);
        if (taken == 0 && slot.Fades <= 0f) return;

        var set = _sets[frameIndex % (uint)_sets.Length];
        WriteTlas(set);
        _vulkan.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, &set, 0, null);
        _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _pipeline);
        int steady = Math.Min(slot.Watch.Steady.Count, MostLights);
        for (int i = 0; i < steady; i++) jobs[MostJobs + i] = (uint)slot.Watch.Steady[i];
        var push = new Push
        {
            JobsAt = at, LightsAt = at + MostJobs, Lights = steady, Block = Array.IndexOf(_slots, slot), Side = Rules.Directions,
            Look = new Vector4(Rules.Albedo, Rules.Farthest, 1f - MathF.Exp(-seconds / MathF.Max(Rules.Fade, 1e-3f)), Rules.Buried),
            Sun = new Vector4(sky.SunShare, 0f),
        };
        if (taken > 0)
        {
            Dispatch(cmd, push, (uint)taken);
            Traced += taken;
            slot.Fades = Rules.Fade * FadesOut;
            Barrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit);
        }
        else slot.Fades -= seconds;
        push.Stage = 1;
        Dispatch(cmd, push, (uint)(block.Count + 63) / 64);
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
        var bindings = new DescriptorSetLayoutBinding[7];
        for (uint i = 0; i < 7; i++)
            bindings[i] = FoxPipelineFactory.Binding(i, i == 0 ? DescriptorType.AccelerationStructureKhr : DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit);
        _setLayout = FoxPipelineFactory.CreateDescriptorSetLayout(vk, _vulkan.Device, bindings);
        PushConstantRange range = new() { StageFlags = ShaderStageFlags.ComputeBit, Size = (uint)sizeof(Push) };
        var layout = _setLayout;
        PipelineLayoutCreateInfo info = new() { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &layout, PushConstantRangeCount = 1, PPushConstantRanges = &range };
        if (vk.CreatePipelineLayout(_vulkan.Device, &info, null, out _pipelineLayout) != Result.Success) throw new Exception("[KeptLightPass] Failed to create the pipeline layout.");

        using var compiler = new RuntimeShaderCompiler();
        byte[] spirv = compiler.LoadShaderFromFile("Assets/Shaders/probe_trace.comp", ShaderKind.ComputeShader);
        fixed (byte* code = spirv)
        {
            ShaderModuleCreateInfo moduleInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)spirv.Length, PCode = (uint*)code };
            if (vk.CreateShaderModule(_vulkan.Device, &moduleInfo, null, out var module) != Result.Success) throw new Exception("[KeptLightPass] Failed to create the shader module.");
            byte* entry = (byte*)Marshal.StringToHGlobalAnsi("main");
            ComputePipelineCreateInfo pipelineInfo = new()
            {
                SType = StructureType.ComputePipelineCreateInfo, Layout = _pipelineLayout,
                Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = entry },
            };
            var result = vk.CreateComputePipelines(_vulkan.Device, default, 1, &pipelineInfo, null, out _pipeline);
            Marshal.FreeHGlobal((IntPtr)entry);
            vk.DestroyShaderModule(_vulkan.Device, module, null);
            if (result != Result.Success) throw new Exception("[KeptLightPass] Failed to create the pipeline.");
        }
    }

    private void CreateSets(uint frames)
    {
        var vk = _vulkan.Vk;
        var sizes = stackalloc DescriptorPoolSize[2];
        sizes[0] = new DescriptorPoolSize { Type = DescriptorType.AccelerationStructureKhr, DescriptorCount = frames };
        sizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = frames * 6 };
        DescriptorPoolCreateInfo poolInfo = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = frames, PoolSizeCount = 2, PPoolSizes = sizes };
        if (vk.CreateDescriptorPool(_vulkan.Device, &poolInfo, null, out _pool) != Result.Success) throw new Exception("[KeptLightPass] Failed to create the descriptor pool.");

        _sets = new DescriptorSet[frames];
        var layouts = stackalloc DescriptorSetLayout[(int)frames];
        for (int i = 0; i < frames; i++) layouts[i] = _setLayout;
        DescriptorSetAllocateInfo alloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = frames, PSetLayouts = layouts };
        fixed (DescriptorSet* sets = _sets)
            if (vk.AllocateDescriptorSets(_vulkan.Device, &alloc, sets) != Result.Success) throw new Exception("[KeptLightPass] Failed to allocate the descriptor sets.");

        var infos = stackalloc DescriptorBufferInfo[6];
        infos[0] = new DescriptorBufferInfo { Buffer = _buffers.LightBuffer, Range = _buffers.LightBufferSize };
        infos[1] = infos[4] = new DescriptorBufferInfo { Buffer = Shown.Handle, Range = Vk.WholeSize };
        infos[2] = new DescriptorBufferInfo { Buffer = Placed.Handle, Range = Vk.WholeSize };
        infos[3] = new DescriptorBufferInfo { Buffer = _traced.Handle, Range = Vk.WholeSize };
        infos[5] = new DescriptorBufferInfo { Buffer = _jobs.Handle, Range = Vk.WholeSize };
        var writes = stackalloc WriteDescriptorSet[6];
        foreach (var set in _sets)
        {
            for (int b = 0; b < 6; b++)
                writes[b] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = (uint)(b + 1), DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &infos[b] };
            vk.UpdateDescriptorSets(_vulkan.Device, 6, writes, 0, null);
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
        _traced?.Dispose();
        _jobs?.Dispose();
    }
}
