using System.Numerics;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;
using Asswipe.Client.Graphics.Buffers;

namespace Asswipe.Client.Graphics.Vulkan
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
        public ulong VertexDeviceAddress { get; set; }
        public ulong IndexDeviceAddress { get; set; }

        /// <summary>Its buffers belong to a <see cref="VulkanPatchPool"/>, and this gives them back instead of freeing them.</summary>
        public Action? GiveBack { get; init; }

        public int RefCount { get; private set; } = 1;
        public AssimpSkeletonData? SkeletonData { get; }

        /// <summary>CPU copy of a skinned mesh's bind-pose vertices (positions + influences) for ray-tracing geometry.</summary>
        public Vertex[]? SkinSourceVertices { get; set; }

        /// <summary>CPU copy of a skinned mesh's triangle list (for painting per-body damage textures in UV space).</summary>
        public uint[]? SkinSourceIndices { get; set; }

        /// <summary>Local-space bounding sphere for fast G-buffer frustum culling (Radius &lt;= 0 disables culling).</summary>
        public Vector3 BoundsCenter { get; set; }
        public float BoundsRadius { get; set; }
        public VulkanMeshAsset(Vk vk, Device device, Buffer vBuffer, DeviceMemory vMem, Buffer iBuffer, DeviceMemory iMem, uint indexCount, VulkanBLAS? blas = null, ulong blasDeviceAddress = 0, AssimpSkeletonData? skeletonData = null)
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
            SkeletonData = skeletonData;
        }

        public void AddRef() => RefCount++;
        public int ReleaseRef() => --RefCount;

        public void Dispose()
        {
            if (GiveBack != null)
            {
                GiveBack();
                return;
            }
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

public sealed class AssimpNodeData
{
    public string Name = string.Empty;
    public Matrix4x4 Transformation;
    public List<AssimpNodeData> Children = new();
}

public sealed class AssimpSkeletonData
{
    /// <summary>Scene root of the imported node tree; local transforms are in System.Numerics (row-vector) form.</summary>
    public AssimpNodeData RootNode = null!;

    /// <summary>Bone name -> (palette slot, inverse bind matrix).</summary>
    public Dictionary<string, (uint Index, Matrix4x4 InvBindPose)> BoneInfo = new();

    /// <summary>Palette slot -> bone name.</summary>
    public string[] BoneNames = Array.Empty<string>();

    public uint BoneCount;
}
