using System.Runtime.InteropServices;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Graphics.Vulkan;

/// <summary>
/// Buffers for many meshes that have the same triangles between other points. Asking the driver for memory is slow, so it is asked for many at a time,
/// and a mesh that goes leaves its buffers to the next one.
/// </summary>
public sealed unsafe class VulkanPatchPool(Vk vk, Device device, KhrAccelerationStructure khrAccel, VulkanBufferManager buffers, Buffer indices, DeviceMemory indexMemory, uint indexCount,
    uint vertexCount, uint stride) : IDisposable
{
    public const BufferUsageFlags Rays = BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;
    private const int AtOnce = 32;

    private readonly record struct Slot(Buffer Points, nint Mapped, VulkanBLAS Blas);

    private readonly List<Slot> _slots = [];
    private readonly Stack<Slot> _free = new();
    private readonly List<DeviceMemory> _memory = [];
    private VulkanBuffer? _scratch;

    /// <summary>Makes a mesh as part of a frame. Disposing it, once the graphics card is done with it, gives its buffers back.</summary>
    public VulkanMeshAsset Make<T>(ReadOnlySpan<T> vertices, CommandBuffer cmd) where T : unmanaged
    {
        if (vertices.Length != vertexCount || sizeof(T) != stride) throw new ArgumentException($"[VulkanPatchPool] Meant for {vertexCount} vertices of {stride} bytes.");
        if (_free.Count == 0) Grow();
        var slot = _free.Pop();
        MemoryMarshal.AsBytes(vertices).CopyTo(new Span<byte>((void*)slot.Mapped, (int)(vertexCount * stride)));
        slot.Blas.Record(cmd, slot.Points, vertexCount, stride, indices, indexCount, _scratch!);
        return new VulkanMeshAsset(vk, device, slot.Points, default, indices, default, indexCount, slot.Blas, slot.Blas.DeviceAddress) { GiveBack = () => _free.Push(slot) };
    }

    private void Grow()
    {
        var points = new Buffer[AtOnce];
        var structures = new VulkanBLAS[AtOnce];
        BufferCreateInfo info = new() { SType = StructureType.BufferCreateInfo, Size = vertexCount * stride, Usage = BufferUsageFlags.VertexBufferBit | Rays, SharingMode = SharingMode.Exclusive };
        for (int i = 0; i < AtOnce; i++)
            if (vk.CreateBuffer(device, &info, null, out points[i]) != Result.Success) throw new Exception("[VulkanPatchPool] Failed to create a buffer.");
        var (pointMemory, pointStep) = Bind(points, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        void* mapped;
        if (vk.MapMemory(device, pointMemory, 0, Vk.WholeSize, 0, &mapped) != Result.Success) throw new Exception("[VulkanPatchPool] Failed to map memory.");

        ulong size = 0;
        for (int i = 0; i < AtOnce; i++)
        {
            structures[i] = new VulkanBLAS(vk, device, khrAccel);
            if (i == 0)
            {
                (size, ulong scratch) = structures[0].SizesOf(points[0], vertexCount, stride, indices, indexCount);
                _scratch ??= VulkanBLAS.CreateScratch(scratch, buffers);
            }
            structures[i].CreateBuffer(size);
        }
        Bind([.. structures.Select(s => s.Buffer)], MemoryPropertyFlags.DeviceLocalBit);
        for (int i = 0; i < AtOnce; i++)
        {
            structures[i].CreateHandle(size);
            var slot = new Slot(points[i], (nint)mapped + (nint)((ulong)i * pointStep), structures[i]);
            _slots.Add(slot);
            _free.Push(slot);
        }
    }

    /// <summary>Gives buffers that are all alike memory, one after the other.</summary>
    private (DeviceMemory Memory, ulong Step) Bind(Buffer[] alike, MemoryPropertyFlags properties)
    {
        var (memory, step) = buffers.AllocateMemoryFor(alike[0], properties, alike.Length);
        _memory.Add(memory);
        for (int i = 0; i < alike.Length; i++)
            if (vk.BindBufferMemory(device, alike[i], memory, (ulong)i * step) != Result.Success) throw new Exception("[VulkanPatchPool] Failed to bind memory.");
        return (memory, step);
    }

    public void Dispose()
    {
        foreach (var slot in _slots)
        {
            slot.Blas.Dispose();
            vk.DestroyBuffer(device, slot.Points, null);
        }
        foreach (var memory in _memory) vk.FreeMemory(device, memory, null);
        _scratch?.Dispose();
        vk.DestroyBuffer(device, indices, null);
        vk.FreeMemory(device, indexMemory, null);
        _scratch = null;
        _slots.Clear();
        _free.Clear();
        _memory.Clear();
    }
}
