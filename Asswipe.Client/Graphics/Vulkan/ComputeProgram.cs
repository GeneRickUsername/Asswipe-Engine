using System.Runtime.InteropServices;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Client.Graphics.Vulkan;

/// <summary>Compute shaders that share one descriptor set layout and one range of push constants, with as many sets of bindings as are asked for (one
/// per frame in flight, or one per step).</summary>
public sealed unsafe class ComputeProgram : IDisposable
{
    private readonly VulkanContext _vulkan;
    private readonly DescriptorSetLayout _setLayout;
    private readonly PipelineLayout _layout;
    private readonly DescriptorPool _pool;
    private readonly DescriptorType[] _types;
    private readonly Dictionary<string, Pipeline> _pipelines = new();

    public DescriptorSet[] Sets { get; }

    /// <param name="types">What each binding is, from 0 on.</param>
    public ComputeProgram(VulkanContext vulkan, uint sets, uint pushSize, params DescriptorType[] types)
    {
        (_vulkan, _types) = (vulkan, types);
        var (vk, device) = (vulkan.Vk, vulkan.Device);
        _setLayout = FoxPipelineFactory.CreateDescriptorSetLayout(vk, device, types.Select((t, i) => FoxPipelineFactory.Binding((uint)i, t, ShaderStageFlags.ComputeBit)).ToArray());
        PushConstantRange range = new() { StageFlags = ShaderStageFlags.ComputeBit, Size = pushSize };
        var setLayout = _setLayout;
        PipelineLayoutCreateInfo info = new() { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout, PushConstantRangeCount = 1, PPushConstantRanges = &range };
        if (vk.CreatePipelineLayout(device, &info, null, out _layout) != Result.Success) throw new Exception("[ComputeProgram] Failed to create the pipeline layout.");

        var sizes = types.GroupBy(t => t).Select(g => new DescriptorPoolSize { Type = g.Key, DescriptorCount = (uint)g.Count() * sets }).ToArray();
        fixed (DescriptorPoolSize* size = sizes)
        {
            DescriptorPoolCreateInfo pool = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = sets, PoolSizeCount = (uint)sizes.Length, PPoolSizes = size };
            if (vk.CreateDescriptorPool(device, &pool, null, out _pool) != Result.Success) throw new Exception("[ComputeProgram] Failed to create the descriptor pool.");
        }
        Sets = new DescriptorSet[sets];
        for (int i = 0; i < Sets.Length; i++)
        {
            DescriptorSetAllocateInfo alloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &setLayout };
            if (vk.AllocateDescriptorSets(device, &alloc, out Sets[i]) != Result.Success) throw new Exception("[ComputeProgram] Failed to allocate the descriptor sets.");
        }
    }

    /// <summary>Compiles a shader the first time it is asked for.</summary>
    public Pipeline Load(string path)
    {
        if (_pipelines.TryGetValue(path, out var made)) return made;
        var (vk, device) = (_vulkan.Vk, _vulkan.Device);
        using var compiler = new RuntimeShaderCompiler();
        byte[] spirv = compiler.LoadShaderFromFile(path, ShaderKind.ComputeShader);
        fixed (byte* code = spirv)
        {
            ShaderModuleCreateInfo moduleInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)spirv.Length, PCode = (uint*)code };
            if (vk.CreateShaderModule(device, &moduleInfo, null, out var module) != Result.Success) throw new Exception($"[ComputeProgram] Failed to create the shader module of {path}.");
            byte* entry = (byte*)Marshal.StringToHGlobalAnsi("main");
            ComputePipelineCreateInfo info = new()
            {
                SType = StructureType.ComputePipelineCreateInfo, Layout = _layout,
                Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = entry },
            };
            var result = vk.CreateComputePipelines(device, _vulkan.PipelineCache, 1, &info, null, out made);
            Marshal.FreeHGlobal((IntPtr)entry);
            vk.DestroyShaderModule(device, module, null);
            if (result != Result.Success) throw new Exception($"[ComputeProgram] Failed to create the pipeline of {path}.");
        }
        return _pipelines[path] = made;
    }

    /// <summary>Binds a buffer in every set.</summary>
    public void Bind(uint binding, Silk.NET.Vulkan.Buffer buffer, ulong size = Vk.WholeSize)
    {
        for (uint set = 0; set < Sets.Length; set++) Bind(set, binding, buffer, size);
    }

    /// <summary>Binds a buffer in one set.</summary>
    public void Bind(uint set, uint binding, Silk.NET.Vulkan.Buffer buffer, ulong size = Vk.WholeSize)
    {
        DescriptorBufferInfo info = new() { Buffer = buffer, Range = size };
        Write(Sets[set], new WriteDescriptorSet { DstBinding = binding, DescriptorType = _types[binding], PBufferInfo = &info });
    }

    /// <summary>Binds a picture in every set.</summary>
    public void Bind(uint binding, ImageView view, Sampler sampler, ImageLayout layout = ImageLayout.ShaderReadOnlyOptimal)
    {
        for (uint set = 0; set < Sets.Length; set++) Bind(set, binding, view, sampler, layout);
    }

    public void Bind(uint set, uint binding, ImageView view, Sampler sampler, ImageLayout layout)
    {
        DescriptorImageInfo info = new() { Sampler = sampler, ImageView = view, ImageLayout = layout };
        Write(Sets[set], new WriteDescriptorSet { DstBinding = binding, DescriptorType = _types[binding], PImageInfo = &info });
    }

    /// <summary>Binds a picture to be written, or one that is read where it was.</summary>
    public void Bind(uint set, uint binding, StorageImage image, Sampler sampler = default) => Bind(set, binding, image.ImageView, sampler, ImageLayout.General);

    /// <summary>Binds the scene to trace.</summary>
    public void Bind(uint set, uint binding, AccelerationStructureKHR scene)
    {
        WriteDescriptorSetAccelerationStructureKHR info = new() { SType = StructureType.WriteDescriptorSetAccelerationStructureKhr, AccelerationStructureCount = 1, PAccelerationStructures = &scene };
        Write(Sets[set], new WriteDescriptorSet { DstBinding = binding, DescriptorType = _types[binding], PNext = &info });
    }

    /// <summary>Runs a shader with what is bound in a set. Set <paramref name="barrier"/> to false when chaining independent dispatches in parallel.</summary>
    public void Run<T>(CommandBuffer cmd, uint set, string path, T push, uint x, uint y = 1, uint z = 1, bool barrier = true) where T : unmanaged
    {
        var vk = _vulkan.Vk;
        var bound = Sets[set];
        if (barrier)
        {
            const AccessFlags srcAccess = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.DepthStencilAttachmentWriteBit | AccessFlags.TransferWriteBit | AccessFlags.AccelerationStructureWriteBitKhr;
            const AccessFlags dstAccess = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
            MemoryBarrier before = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess };
            vk.CmdPipelineBarrier(cmd,
                PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.LateFragmentTestsBit | PipelineStageFlags.TransferBit | PipelineStageFlags.AccelerationStructureBuildBitKhr,
                PipelineStageFlags.ComputeShaderBit, 0, 1, &before, 0, null, 0, null);
        }
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _layout, 0, 1, &bound, 0, null);
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, Load(path));
        vk.CmdPushConstants(cmd, _layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(T), &push);
        vk.CmdDispatch(cmd, x, y, z);
    }

    /// <summary>Runs a shader via GPU-generated indirect dispatch dimensions (x, y, z uvec3 at <paramref name="offset"/>).</summary>
    public void RunIndirect<T>(CommandBuffer cmd, uint set, string path, T push, Silk.NET.Vulkan.Buffer indirect, ulong offset = 0) where T : unmanaged
    {
        var vk = _vulkan.Vk;
        var bound = Sets[set];
        const AccessFlags srcAccess = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.DepthStencilAttachmentWriteBit | AccessFlags.TransferWriteBit | AccessFlags.AccelerationStructureWriteBitKhr;
        const AccessFlags dstAccess = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.IndirectCommandReadBit;
        MemoryBarrier before = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess };
        vk.CmdPipelineBarrier(cmd,
            PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.LateFragmentTestsBit | PipelineStageFlags.TransferBit | PipelineStageFlags.AccelerationStructureBuildBitKhr,
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.DrawIndirectBit, 0, 1, &before, 0, null, 0, null);
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _layout, 0, 1, &bound, 0, null);
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, Load(path));
        vk.CmdPushConstants(cmd, _layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(T), &push);
        vk.CmdDispatchIndirect(cmd, indirect, offset);
    }

    private void Write(DescriptorSet set, WriteDescriptorSet write)
    {
        (write.SType, write.DstSet, write.DescriptorCount) = (StructureType.WriteDescriptorSet, set, 1);
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
    }

    public void Dispose()
    {
        var (vk, device) = (_vulkan.Vk, _vulkan.Device);
        foreach (var pipeline in _pipelines.Values) vk.DestroyPipeline(device, pipeline, null);
        vk.DestroyPipelineLayout(device, _layout, null);
        vk.DestroyDescriptorPool(device, _pool, null);
        vk.DestroyDescriptorSetLayout(device, _setLayout, null);
    }
}
