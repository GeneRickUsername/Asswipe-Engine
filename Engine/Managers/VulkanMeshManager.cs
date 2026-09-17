using System.Numerics;
using System.Runtime.CompilerServices;
using Asswipe.Engine.Components;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Assimp;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Buffer = Silk.NET.Vulkan.Buffer;
using File = System.IO.File;

namespace Asswipe.Engine.Managers;

public class VulkanMeshManager : EngineClass, IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly KhrAccelerationStructure _khrAccel;
    private readonly VulkanBufferManager _bufferManager;
    private readonly Assimp _assimp;

    private readonly Dictionary<string, uint> _pathToId = new();
    private readonly Dictionary<uint, VulkanMeshAsset> _loadedMeshes = new();
    private readonly HashSet<uint> _freeMeshIds = new();
    private uint _nextMeshId = 1;

    private readonly DeferredDeletionQueue _deletionQueue = new();

    public VulkanMeshManager(
        Vk vk,
        Device device,
        PhysicalDevice physicalDevice,
        KhrAccelerationStructure khrAccel,
        VulkanBufferManager bufferManager)
    {
        _vk = vk;
        _device = device;
        _physicalDevice = physicalDevice;
        _khrAccel = khrAccel;
        _bufferManager = bufferManager;
        _assimp = Assimp.GetApi();
    }

    public void Tick()
    {
        _deletionQueue.ProcessQueue();
    }

    private void TrimFreeIds()
    {
        // Shrink _nextMeshId downwards as long as the ID immediately preceding it is marked free
        while (_nextMeshId > 1 && _freeMeshIds.Contains(_nextMeshId - 1))
        {
            _nextMeshId--;
            _freeMeshIds.Remove(_nextMeshId);
        }
    }

    private uint GetNextMeshId()
    {
        // Clean up any trailing free IDs that sit at the end of the range
        TrimFreeIds();

        if (_freeMeshIds.Count > 0)
        {
            uint reusedId = _freeMeshIds.First();
            _freeMeshIds.Remove(reusedId);
            return reusedId;
        }

        return _nextMeshId++;
    }

    public uint GetOrLoadMesh(string path)
    {
        if (_pathToId.TryGetValue(path, out uint id))
        {
            _loadedMeshes[id].AddRef();
            return id;
        }

        VulkanMeshAsset meshAsset = LoadMeshFromFile(path);
        uint newId = GetNextMeshId();

        _loadedMeshes[newId] = meshAsset;
        _pathToId[path] = newId;

        return newId;
    }

    public VulkanMeshAsset? GetMesh(uint meshId)
    {
        return _loadedMeshes.TryGetValue(meshId, out var mesh) ? mesh : null;
    }

    public void UnloadMesh(uint meshId)
    {
        if (!_loadedMeshes.TryGetValue(meshId, out var meshAsset)) return;

        if (meshAsset.ReleaseRef() > 0)
            return;

        // Instead of meshAsset.Dispose() directly:
        _deletionQueue.Enqueue(meshAsset);

        _loadedMeshes.Remove(meshId);

        string? targetPath = null;
        foreach (var pair in _pathToId)
        {
            if (pair.Value == meshId) { targetPath = pair.Key; break; }
        }
        if (targetPath != null) _pathToId.Remove(targetPath);

        _freeMeshIds.Add(meshId);
        TrimFreeIds();

        LogInfo($"Queued Mesh ID {meshId} for deferred disposal on tick {_deletionQueue.CurrentFrameIndex}.");
    }

    private unsafe VulkanMeshAsset LoadMeshFromFile(string filePath)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"[Mesh Error] Could not find mesh file at path: '{filePath}'", Path.GetFullPath(filePath));
        }

        Scene* scene = _assimp.ImportFile(filePath, (uint)(PostProcessSteps.Triangulate | PostProcessSteps.GenerateNormals | PostProcessSteps.FlipUVs));

        if (scene == null || (scene->MFlags & (uint)SceneFlags.Incomplete) != 0 || scene->MRootNode == null)
        {
            string assimpError = _assimp.GetErrorStringS();
            throw new Exception($"[Assimp Error] Failed to parse mesh file '{filePath}': {assimpError}");
        }

        Mesh* mesh = scene->MMeshes[0];
        List<Vertex> vertices = new();
        List<uint> indices = new();

        for (uint i = 0; i < mesh->MNumVertices; i++)
        {
            Vertex v = new Vertex
            {
                Position = new Vector3(mesh->MVertices[i].X, mesh->MVertices[i].Y, mesh->MVertices[i].Z),
                Normal = mesh->MNormals != null ? new Vector3(mesh->MNormals[i].X, mesh->MNormals[i].Y, mesh->MNormals[i].Z) : Vector3.Zero,
                UV = mesh->MTextureCoords[0] != null ? new Vector2(mesh->MTextureCoords[0][i].X, mesh->MTextureCoords[0][i].Y) : Vector2.Zero
            };
            vertices.Add(v);
        }

        for (uint i = 0; i < mesh->MNumFaces; i++)
        {
            Face face = mesh->MFaces[i];
            for (uint j = 0; j < face.MNumIndices; j++)
                indices.Add(face.MIndices[j]);
        }

        _assimp.FreeScene(scene);

        // Usage flags configured for Ray Tracing BLAS support
        BufferUsageFlags vertexUsage = BufferUsageFlags.VertexBufferBit
                                     | BufferUsageFlags.ShaderDeviceAddressBit
                                     | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;

        BufferUsageFlags indexUsage = BufferUsageFlags.IndexBufferBit
                                    | BufferUsageFlags.ShaderDeviceAddressBit
                                    | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;

        CreateGpuBuffer(vertices.ToArray(), vertexUsage, out Buffer vBuffer, out DeviceMemory vMemory);
        CreateGpuBuffer(indices.ToArray(), indexUsage, out Buffer iBuffer, out DeviceMemory iMemory);

        // Build Acceleration Structure (BLAS)
        var blas = new VulkanBLAS(_vk, _device, _khrAccel);
        blas.Build(
            _physicalDevice,
            vBuffer,
            (uint)vertices.Count,
            (uint)sizeof(Vertex),
            iBuffer,
            (uint)indices.Count,
            _bufferManager
        );

        return new VulkanMeshAsset(_vk, _device, vBuffer, vMemory, iBuffer, iMemory, (uint)indices.Count, blas, blas.DeviceAddress);
    }

    private unsafe void CreateGpuBuffer<T>(T[] data, BufferUsageFlags usage, out Buffer buffer, out DeviceMemory memory) where T : unmanaged
    {
        if (_device.Handle == 0)
            throw new InvalidOperationException("[Vulkan Error] Attempted to create a Vulkan Buffer before the VkDevice was initialized!");

        ulong bufferSize = (ulong)(sizeof(T) * data.Length);

        BufferCreateInfo bufferInfo = new BufferCreateInfo
        { SType = StructureType.BufferCreateInfo, Size = bufferSize, Usage = usage, SharingMode = SharingMode.Exclusive };

        _vk.CreateBuffer(_device, &bufferInfo, null, out buffer);

        memory = _bufferManager.AllocateBufferMemory(buffer, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        void* mappedPtr;
        _vk.MapMemory(_device, memory, 0, bufferSize, 0, &mappedPtr);
        fixed (T* ptr = data)
        {
            System.Buffer.MemoryCopy(ptr, mappedPtr, bufferSize, bufferSize);
        }
        _vk.UnmapMemory(_device, memory);
    }

    public uint UploadDynamicMesh<T>(T[] vertices, uint[] indices) where T : unmanaged
    {
        if (vertices == null || vertices.Length == 0 || indices == null || indices.Length == 0)
            return 0;

        BufferUsageFlags vertexUsage = BufferUsageFlags.VertexBufferBit
                                     | BufferUsageFlags.ShaderDeviceAddressBit
                                     | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr
                                     | BufferUsageFlags.TransferDstBit;

        BufferUsageFlags indexUsage = BufferUsageFlags.IndexBufferBit
                                    | BufferUsageFlags.ShaderDeviceAddressBit
                                    | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr
                                    | BufferUsageFlags.TransferDstBit;

        CreateGpuBuffer(vertices, vertexUsage, out Buffer vBuffer, out DeviceMemory vMemory);
        CreateGpuBuffer(indices, indexUsage, out Buffer iBuffer, out DeviceMemory iMemory);

        var blas = new VulkanBLAS(_vk, _device, _khrAccel);
        unsafe
        {
            blas.Build(
                _physicalDevice,
                vBuffer,
                (uint)vertices.Length,
                (uint)sizeof(T),
                iBuffer,
                (uint)indices.Length,
                _bufferManager
            );
        }

        VulkanMeshAsset meshAsset = new VulkanMeshAsset(_vk, _device, vBuffer, vMemory, iBuffer, iMemory, (uint)indices.Length, blas, blas.DeviceAddress);

        uint newId = GetNextMeshId();
        _loadedMeshes[newId] = meshAsset;
        LogInfo($"Added unique mesh at ID: {newId}");

        return newId;
    }

    public uint UploadDynamicMesh(TextCurveVertex[] vertices, uint[] indices)
    {
        return UploadDynamicMesh<TextCurveVertex>(vertices, indices);
    }

    public void Dispose()
    {
        _deletionQueue.DisposeAll();
        foreach (var mesh in _loadedMeshes.Values) mesh.Dispose();
        _loadedMeshes.Clear();
        _pathToId.Clear();
        _freeMeshIds.Clear();
    }
}