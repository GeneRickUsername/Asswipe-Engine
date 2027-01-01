using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Managers;
using Asswipe.Client.Graphics.Vulkan;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Effects;

/// <summary>What the effects know of the camera and how strong they are (view.glsl has the same).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct EffectView
{
    /// <summary>Between the picture and places measured from the camera.</summary>
    public Matrix4x4 InvViewProj, ViewProj;
    public Vector4 Camera, Forward, Ambient, Sun, Reflect, Halo, Focus;
    public LensWater Water;
}

/// <summary>Holds it on the graphics card.</summary>
public sealed unsafe class EffectViewBuffer : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;

    public VulkanBuffer Buffer { get; private set; } = null!;

    public void Initialize() => Buffer = _buffers.CreateBuffer((ulong)sizeof(EffectView), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit);

    /// <summary>Outside any rendering pass.</summary>
    public void Send(CommandBuffer cmd, EffectView view)
    {
        const AccessFlags all = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
        MemoryBarrier barrier = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = all, DstAccessMask = all };
        _vulkan.Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit, PipelineStageFlags.TransferBit, 0, 1, &barrier, 0, null, 0, null);
        _vulkan.Vk.CmdUpdateBuffer(cmd, Buffer.Handle, 0, (ulong)sizeof(EffectView), &view);
        // ComputeProgram.Run waits for it.
    }

    public void Dispose() => Buffer?.Dispose();
}
