using System.Numerics;
using System.Runtime.CompilerServices;
using Asswipe.Engine.Components;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Assimp;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;
using File = System.IO.File;

namespace Asswipe.Engine.Managers;

public class VulkanMeshManager : EngineClass, IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly Assimp _assimp;

    private readonly Dictionary<string, uint> _pathToId = new();
    private readonly Dictionary<uint, VulkanMeshAsset> _loadedMeshes = new();
    private readonly HashSet<uint> _freeMeshIds = new();
    private uint _nextMeshId = 1;

    public VulkanMeshManager(Vk vk, Device device, PhysicalDevice physicalDevice)
    {
        _vk = vk;
        _device = device;
        _physicalDevice = physicalDevice;
        _assimp = Assimp.GetApi();
    }

    private uint GetNextMeshId()
    {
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

        if (meshAsset.ReleaseRef() <= 0)
        {
            meshAsset.Dispose();
            _loadedMeshes.Remove(meshId);

            // Clear path mapping
            string? targetPath = null;
            foreach (var pair in _pathToId)
            {
                if (pair.Value == meshId) { targetPath = pair.Key; break; }
            }
            if (targetPath != null) _pathToId.Remove(targetPath);

            // Recycle Mesh ID
            _freeMeshIds.Add(meshId);

            LogInfo($"Unloaded Mesh ID {meshId} from GPU memory and recycled ID.");
        }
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

        Mesh* mesh = scene->MMeshes[0]; // Load first mesh primitive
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

        // Create Vulkan Vertex & Index Buffers
        CreateGpuBuffer(vertices.ToArray(), BufferUsageFlags.VertexBufferBit, out Buffer vBuffer, out DeviceMemory vMemory);
        CreateGpuBuffer(indices.ToArray(), BufferUsageFlags.IndexBufferBit, out Buffer iBuffer, out DeviceMemory iMemory);

        return new VulkanMeshAsset(_vk, _device, vBuffer, vMemory, iBuffer, iMemory, (uint)indices.Count);
    }

    private unsafe void CreateGpuBuffer<T>(T[] data, BufferUsageFlags usage, out Buffer buffer, out DeviceMemory memory) where T : unmanaged
    {
        if (_device.Handle == 0)
            throw new InvalidOperationException("[Vulkan Error] Attempted to create a Vulkan Buffer before the VkDevice was initialized!");

        ulong bufferSize = (ulong)(sizeof(T) * data.Length);

        BufferCreateInfo bufferInfo = new BufferCreateInfo
        { SType = StructureType.BufferCreateInfo, Size = bufferSize, Usage = usage, SharingMode = SharingMode.Exclusive };

        _vk.CreateBuffer(_device, &bufferInfo, null, out buffer);

        MemoryRequirements memReqs;
        _vk.GetBufferMemoryRequirements(_device, buffer, &memReqs);

        MemoryAllocateInfo allocInfo = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit)
        };

        _vk.AllocateMemory(_device, &allocInfo, null, out memory);
        _vk.BindBufferMemory(_device, buffer, memory, 0);

        void* mappedPtr;
        _vk.MapMemory(_device, memory, 0, bufferSize, 0, &mappedPtr);
        fixed (T* ptr = data)
        {
            System.Buffer.MemoryCopy(ptr, mappedPtr, bufferSize, bufferSize);
        }
        _vk.UnmapMemory(_device, memory);
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out PhysicalDeviceMemoryProperties memProperties);
        for (int i = 0; i < memProperties.MemoryTypeCount; i++)
        {
            if ((typeFilter & 1 << i) != 0 && (memProperties.MemoryTypes[i].PropertyFlags & properties) == properties)
                return (uint)i;
        }
        throw new Exception("Failed to find suitable Vulkan memory type.");
    }

    private unsafe void ProcessBones(Mesh* mesh, List<SkinnedVertex> vertices, Dictionary<string, BoneInfo> boneMapping)
    {
        for (int i = 0; i < mesh->MNumBones; i++)
        {
            Bone* bone = mesh->MBones[i];
            string boneName = bone->MName.AsString;
            int boneId;

            if (!boneMapping.TryGetValue(boneName, out BoneInfo? info))
            {
                boneId = boneMapping.Count;
                info = new BoneInfo
                {
                    Id = boneId,
                    OffsetMatrix = Matrix4x4.Transpose(Unsafe.Read<Matrix4x4>(&bone->MOffsetMatrix))
                };
                boneMapping[boneName] = info;
            }
            else
            {
                boneId = info.Id;
            }

            // Attach weights to vertices
            for (int j = 0; j < bone->MNumWeights; j++)
            {
                VertexWeight weight = bone->MWeights[j];
                uint vertexId = weight.MVertexId;
                float weightVal = weight.MWeight;

                var vertArray = vertices.ToArray();
                // Insert bone ID & Weight into vertex slot (0..3)
                AddBoneData(ref vertArray[(int)vertexId], boneId, weightVal);
            }
        }
    }

    /// <summary>
    /// Uploads dynamic geometry (e.g., UI text, procedural meshes) directly to GPU memory and returns a Mesh ID handle.
    /// </summary>
    public uint UploadDynamicMesh<T>(T[] vertices, uint[] indices) where T : unmanaged
    {
        if (vertices == null || vertices.Length == 0 || indices == null || indices.Length == 0)
            return 0;

        // 1. Allocate GPU buffers for vertices and indices
        CreateGpuBuffer(vertices, BufferUsageFlags.VertexBufferBit, out Buffer vBuffer, out DeviceMemory vMemory);
        CreateGpuBuffer(indices, BufferUsageFlags.IndexBufferBit, out Buffer iBuffer, out DeviceMemory iMemory);

        // 2. Wrap into VulkanMeshAsset
        VulkanMeshAsset meshAsset = new VulkanMeshAsset(_vk, _device, vBuffer, vMemory, iBuffer, iMemory, (uint)indices.Length);

        // 3. Register asset with a recycled or new unique mesh ID
        uint newId = GetNextMeshId();
        _loadedMeshes[newId] = meshAsset;
        LogInfo($"Added unique mesh at ID: {newId}");

        return newId;
    }

    /// <summary>
    /// Convenient overload specifically for TextCurveVertex output from GlyphTriangulator.
    /// </summary>
    public uint UploadDynamicMesh(TextCurveVertex[] vertices, uint[] indices)
    {
        return UploadDynamicMesh<TextCurveVertex>(vertices, indices);
    }

    private void AddBoneData(ref SkinnedVertex vertex, int boneId, float weight)
    {
        // Find empty slot in BoneWeights (where weight == 0) and assign boneId + weight
        if (vertex.BoneWeights.X == 0.0f) { vertex.BoneIndices.X = boneId; vertex.BoneWeights.X = weight; }
        else if (vertex.BoneWeights.Y == 0.0f) { vertex.BoneIndices.Y = boneId; vertex.BoneWeights.Y = weight; }
        else if (vertex.BoneWeights.Z == 0.0f) { vertex.BoneIndices.Z = boneId; vertex.BoneWeights.Z = weight; }
        else if (vertex.BoneWeights.W == 0.0f) { vertex.BoneIndices.W = boneId; vertex.BoneWeights.W = weight; }
    }

    public void Dispose()
    {
        foreach (var mesh in _loadedMeshes.Values) mesh.Dispose();
        _loadedMeshes.Clear();
        _pathToId.Clear();
        _freeMeshIds.Clear();
    }
}