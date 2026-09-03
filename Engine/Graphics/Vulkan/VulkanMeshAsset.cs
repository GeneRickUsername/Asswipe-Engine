using System;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Graphics.Vulkan
{
    public class VulkanMeshAsset : IDisposable
    {
        private readonly Vk _vk;
        private readonly Device _device;

        public Buffer VertexBuffer { get; private set; }
        public DeviceMemory VertexMemory { get; private set; }
        public Buffer IndexBuffer { get; private set; }
        public DeviceMemory IndexMemory { get; private set; }
        public uint IndexCount { get; private set; }

        // BLAS properties for Ray Tracing
        public VulkanBLAS? Blas { get; set; }
        public ulong BlasDeviceAddress { get; set; }

        public int RefCount { get; private set; } = 1;

        public VulkanMeshAsset(Vk vk, Device device, Buffer vBuffer, DeviceMemory vMem, Buffer iBuffer, DeviceMemory iMem, uint indexCount, VulkanBLAS? blas = null, ulong blasDeviceAddress = 0)
        {
            _vk = vk;
            _device = device;
            VertexBuffer = vBuffer;
            VertexMemory = vMem;
            IndexBuffer = iBuffer;
            IndexMemory = iMem;
            IndexCount = indexCount;
            Blas = blas;
            BlasDeviceAddress = blasDeviceAddress;
        }

        public void AddRef() => RefCount++;
        public int ReleaseRef() => --RefCount;

        public void Dispose()
        {
            unsafe
            {
                Blas?.Dispose();
                if (VertexBuffer.Handle != 0) _vk.DestroyBuffer(_device, VertexBuffer, null);
                if (VertexMemory.Handle != 0) _vk.FreeMemory(_device, VertexMemory, null);
                if (IndexBuffer.Handle != 0) _vk.DestroyBuffer(_device, IndexBuffer, null);
                if (IndexMemory.Handle != 0) _vk.FreeMemory(_device, IndexMemory, null);
            }
        }
    }
}