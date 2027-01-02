using System.Numerics;
using System.Runtime.CompilerServices;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Models;
using Silk.NET.Assimp;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Buffer = Silk.NET.Vulkan.Buffer;
using Dependency = Asswipe.Engine.DependencyAttribute;
using File = System.IO.File;

namespace Asswipe.Client.Managers;

public class VulkanMeshManager : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    private Vk _vk => _vulkan.Vk;
    private Device _device => _vulkan.Device;
    private PhysicalDevice _physicalDevice => _vulkan.PhysicalDevice;
    private KhrAccelerationStructure _khrAccel => _ray.KhrAccel;
    private readonly Assimp _assimp;

    private readonly Dictionary<string, uint> _pathToId = new();
    private readonly Dictionary<uint, VulkanMeshAsset> _loadedMeshes = new();
    private readonly HashSet<uint> _freeMeshIds = new();
    private uint _nextMeshId = 1;

    private readonly DeferredDeletionQueue _deletionQueue = new();
    /// <summary>What meshes with the same triangles are made in (<see cref="UploadPatch"/>).</summary>
    private readonly Dictionary<uint[], VulkanPatchPool> _patches = new(ReferenceEqualityComparer.Instance);

    public VulkanMeshManager()
    {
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

    /// <param name="offset">Moves a static mesh (m), for a model whose origin isn't where the entity's is.</param>
    public uint GetOrLoadMesh(string path, Vector3 offset = default)
    {
        string key = offset == default ? path : $"{path}@{offset.X:R},{offset.Y:R},{offset.Z:R}";
        if (_pathToId.TryGetValue(key, out uint id))
        {
            _loadedMeshes[id].AddRef();
            return id;
        }

        VulkanMeshAsset meshAsset = LoadMeshFromFile(path, offset);
        uint newId = GetNextMeshId();

        _loadedMeshes[newId] = meshAsset;
        _pathToId[key] = newId;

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
        if (targetPath != null)
        {
            _pathToId.Remove(targetPath);
            LogInfo($"Queued mesh {targetPath} for deferred disposal.");
        }

        _freeMeshIds.Add(meshId);
        TrimFreeIds();
    }

    private VulkanMeshAsset LoadMeshFromFile(string filePath, Vector3 offset) => Upload(ReadFile(filePath, offset));

    /// <summary>
    /// A mesh that is worked out instead of loaded. It is made once for as long as something uses it, and
    /// <paramref name="key"/> names it as a path names a file.
    /// </summary>
    public uint GetOrMake(string key, Func<MeshData> make)
    {
        if (_pathToId.TryGetValue(key, out uint id))
        {
            _loadedMeshes[id].AddRef();
            return id;
        }
        var asset = Upload(make());
        uint made = GetNextMeshId();
        _loadedMeshes[made] = asset;
        _pathToId[key] = made;
        return made;
    }

    /// <summary>The next one that asks for <paramref name="key"/> gets it made anew. Who has the old one keeps it.</summary>
    public void Forget(string key) => _pathToId.Remove(key);

    /// <summary>Reads a model without putting it on the graphics card.</summary>
    public unsafe MeshData ReadFile(string filePath, Vector3 offset = default)
    {
        filePath = Asswipe.Shared.Engine.AssetPaths.Resolve(filePath);
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Mesh not found: '{filePath}'");

        Scene* scene = _assimp.ImportFile(filePath, (uint)(PostProcessSteps.Triangulate | PostProcessSteps.GenerateNormals | PostProcessSteps.FlipUVs | PostProcessSteps.LimitBoneWeights));
        if (scene == null || (scene->MFlags & (uint)SceneFlags.Incomplete) != 0 || scene->MRootNode == null || scene->MNumMeshes == 0)
            throw new Exception($"[Assimp Error] Failed to parse: {_assimp.GetErrorStringS()}");

        Mesh* mesh = scene->MMeshes[0];
        // A model made of several objects (a sword's blade, guard and grip; a character's body and eyes) comes in as one
        // mesh per object: they are all loaded, as one. In a skinned model each mesh lists its own bones, which are
        // merged by name into one palette (see ReadSkeleton).
        bool skinned = false;
        for (uint m = 0; m < scene->MNumMeshes; m++)
            if (scene->MMeshes[m]->MNumBones > 0) { skinned = true; break; }

        var parts = new List<IntPtr>();
        for (uint m = 0; m < scene->MNumMeshes; m++)
            if (scene->MMeshes[m]->MNumVertices > 0) parts.Add((IntPtr)scene->MMeshes[m]);
        if (parts.Count == 0) parts.Add((IntPtr)mesh);

        uint vertexCount = 0;
        foreach (var p in parts) vertexCount += ((Mesh*)p)->MNumVertices;
        var vertices = new Vertex[vertexCount];
        List<uint> indices = new();

        uint baseVertex = 0;
        foreach (var p in parts)
        {
            Mesh* part = (Mesh*)p;
            for (uint k = 0; k < part->MNumVertices; k++)
            {
                uint i = baseVertex + k;
                vertices[i] = new Vertex
                {
                    Position = new Vector3(part->MVertices[k].X, part->MVertices[k].Y, part->MVertices[k].Z),
                    Normal = part->MNormals != null ? new Vector3(part->MNormals[k].X, part->MNormals[k].Y, part->MNormals[k].Z) : Vector3.Zero,
                    UV = part->MTextureCoords[0] != null ? new Vector2(part->MTextureCoords[0][k].X, part->MTextureCoords[0][k].Y) : Vector2.Zero,
                    Color = Vector4.One
                };

                // UV1 (material slot, extra) and UV2 (detail UVs) come from the file's second and third UV maps when it has them.
                // FlipUVs flipped V on every channel; UV1 holds data, not a texture position, so undo it there.
                if (part->MTextureCoords[1] != null)
                    vertices[i].UV1 = new Vector2(part->MTextureCoords[1][k].X, 1f - part->MTextureCoords[1][k].Y);
                vertices[i].UV2 = part->MTextureCoords[2] != null
                    ? new Vector2(part->MTextureCoords[2][k].X, part->MTextureCoords[2][k].Y)
                    : vertices[i].UV0; // no detail map: tile the overlay over the main UVs
            }

            for (uint f = 0; f < part->MNumFaces; f++)
            {
                Face face = part->MFaces[f];
                for (uint j = 0; j < face.MNumIndices; j++)
                    indices.Add(baseVertex + face.MIndices[j]);
            }
            baseVertex += part->MNumVertices;
        }

        // Extract skeleton + per-vertex influences before releasing the unmanaged scene pointer.
        AssimpSkeletonData? skeletonData = null;
        if (skinned)
        {
            skeletonData = ReadSkeleton(scene, parts, vertices, filePath); // converts to metres itself
        }
        else
        {
            PlaceParts(scene, parts, vertices);
            SceneUnits.ScaleVertices(vertices, SceneScale.MetresPerUnit(scene));
            if (offset != default)
                for (int i = 0; i < vertices.Length; i++) vertices[i].Position += offset;
        }

        _assimp.FreeScene(scene);
        return new MeshData(vertices, indices.ToArray(), skeletonData);
    }

    private unsafe VulkanMeshAsset Upload(MeshData mesh)
    {
        var (vertices, indices, skeletonData) = mesh;
        BufferUsageFlags vertexUsage = BufferUsageFlags.VertexBufferBit | BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;
        BufferUsageFlags indexUsage = BufferUsageFlags.IndexBufferBit | BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;

        CreateGpuBuffer(vertices, vertexUsage, out Buffer vBuffer, out DeviceMemory vMemory);
        CreateGpuBuffer(indices, indexUsage, out Buffer iBuffer, out DeviceMemory iMemory);

        var blas = new VulkanBLAS(_vk, _device, _khrAccel);
        blas.Build(_physicalDevice, vBuffer, (uint)vertices.Length, (uint)sizeof(Vertex), iBuffer, (uint)indices.Length, _buffer);

        ComputeBounds(vertices, out Vector3 boundsCenter, out float boundsRadius);
        return new VulkanMeshAsset(_vk, _device, vBuffer, vMemory, iBuffer, iMemory, (uint)indices.Length, blas, blas.DeviceAddress, skeletonData)
        {
            // Kept for SkinnedBlasCache, which re-skins the mesh on the CPU so shadows follow the pose.
            SkinSourceVertices = skeletonData != null ? vertices : null,
            // Kept for BodyDamageSystem, which paints hits into the body's damage texture through these triangles' UV0.
            SkinSourceIndices = skeletonData != null ? indices : null,
            BoundsCenter = boundsCenter,
            BoundsRadius = boundsRadius
        };
    }

    private static void ComputeBounds(Vertex[] vertices, out Vector3 center, out float radius)
    {
        if (vertices == null || vertices.Length == 0) { center = Vector3.Zero; radius = 0f; return; }
        Vector3 min = vertices[0].Position, max = min;
        for (int i = 1; i < vertices.Length; i++)
        {
            var p = vertices[i].Position;
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        center = (min + max) * 0.5f;
        float maxR2 = 0f;
        for (int i = 0; i < vertices.Length; i++)
        {
            float d2 = Vector3.DistanceSquared(vertices[i].Position, center);
            if (d2 > maxR2) maxR2 = d2;
        }
        radius = MathF.Sqrt(maxR2);
    }

    /// <summary>Puts each part of a static model where its node has it.</summary>
    private static unsafe void PlaceParts(Scene* scene, List<IntPtr> parts, Vertex[] vertices)
    {
        int first = 0;
        foreach (var part in parts)
        {
            uint index = 0;
            while (index < scene->MNumMeshes && (IntPtr)scene->MMeshes[index] != part) index++;
            int end = first + (int)((Mesh*)part)->MNumVertices;
            var place = SceneNodes.GlobalOf(scene, index);
            if (!place.IsIdentity)
            {
                var turn = SceneNodes.ForNormals(place);
                for (int i = first; i < end; i++)
                {
                    vertices[i].Position = Vector3.Transform(vertices[i].Position, place);
                    var normal = Vector3.TransformNormal(vertices[i].Normal, turn);
                    if (normal.LengthSquared() > 0f) vertices[i].Normal = Vector3.Normalize(normal);
                }
            }
            first = end;
        }
    }

    /// <summary>
    /// Reads bone names, inverse bind matrices and the node tree, and writes the strongest four normalised influences
    /// into each vertex. Palette slot = Assimp bone index (the order <c>mesh->MBones</c> lists them in).
    /// </summary>
    private unsafe AssimpSkeletonData ReadSkeleton(Scene* scene, List<IntPtr> parts, Vertex[] vertices, string filePath)
    {
        // Bones are merged by name across the meshes: a bone used by several meshes gets one palette slot.
        var boneNames = new List<string>();
        var slotByName = new Dictionary<string, uint>();
        var slotOffsets = new List<Matrix4x4>();
        foreach (var p in parts)
        {
            Mesh* m = (Mesh*)p;
            for (uint i = 0; i < m->MNumBones; i++)
            {
                Bone* bone = m->MBones[i];
                string name = bone->MName.AsString;
                if (slotByName.ContainsKey(name)) continue;
                slotByName[name] = (uint)boneNames.Count;
                boneNames.Add(name);
                // Assimp matrices are row-major with column vectors; System.Numerics uses row vectors, hence the transpose.
                slotOffsets.Add(Matrix4x4.Transpose(bone->MOffsetMatrix));
            }
        }

        uint boneCount = (uint)boneNames.Count;
        var skeletonData = new AssimpSkeletonData
        {
            BoneCount = boneCount,
            BoneNames = boneNames.ToArray(),
            RootNode = ReadNodeHierarchy(scene->MRootNode)
        };
        for (int i = 0; i < boneCount; i++)
            skeletonData.BoneInfo[boneNames[i]] = ((uint)i, slotOffsets[i]);

        var weights = new SkinWeights(vertices.Length, boneCount);

        uint baseVertex = 0;
        uint meshIndexInScene = 0;
        foreach (var p in parts)
        {
            Mesh* m = (Mesh*)p;
            for (uint i = 0; i < m->MNumBones; i++)
            {
                Bone* bone = m->MBones[i];
                uint slot = slotByName[bone->MName.AsString];
                for (uint w = 0; w < bone->MNumWeights; w++)
                {
                    VertexWeight vw = bone->MWeights[w];
                    if (vw.MVertexId >= m->MNumVertices) { weights.Add(uint.MaxValue, slot, vw.MWeight); continue; }
                    weights.Add(baseVertex + vw.MVertexId, slot, vw.MWeight);
                }
            }

            // A part with no bones of its own (eyes, a visor) is rigid: it follows the nearest bone above the node that holds it.
            if (m->MNumBones == 0)
            {
                for (uint k = 0; k < scene->MNumMeshes; k++)
                    if (scene->MMeshes[k] == m) { meshIndexInScene = k; break; }
                string? bound = FindRigidBone(scene->MRootNode, meshIndexInScene, slotByName);
                if (bound != null)
                    for (uint v = 0; v < m->MNumVertices; v++)
                        weights.Add(baseVertex + v, slotByName[bound], 1f);
            }
            baseVertex += m->MNumVertices;
        }

        int unweighted = weights.WriteTo(vertices);
        if (unweighted > 0 || weights.RejectedInfluences > 0 || weights.DroppedInfluences > 0)
        {
            LogWarning($"'{filePath}': {unweighted} unweighted vertices, {weights.RejectedInfluences} invalid and " +
                       $"{weights.DroppedInfluences} excess (>4) bone influences.");
        }

        // Move the bind pose into skeleton space (see SkinBindSpace) and rewrite the inverse bind matrices to match.
        var offsets = new Matrix4x4[boneCount];
        foreach (var (_, (index, invBind)) in skeletonData.BoneInfo)
            offsets[index] = invBind;

        Matrix4x4 meshNodeGlobal = SceneNodes.GlobalOf(scene, meshIndex: 0);
        var convention = SkinBindSpace.Bake(vertices, meshNodeGlobal, skeletonData.RootNode.Transformation, offsets);
        if (convention == SkinBindSpace.OffsetConvention.SceneSpace)
            LogInfo($"'{filePath}': bone offsets are scene-space; baked the mesh node transform into the bind pose.");

        foreach (var name in skeletonData.BoneInfo.Keys.ToList())
        {
            uint index = skeletonData.BoneInfo[name].Index;
            skeletonData.BoneInfo[name] = (index, offsets[index]);
        }

        // Last, once everything is in skeleton space: scene units -> metres for vertices, bind matrices and node tree.
        float metresPerUnit = SceneScale.MetresPerUnit(scene);
        SceneUnits.ScaleVertices(vertices, metresPerUnit);
        SceneUnits.ScaleSkeleton(skeletonData, metresPerUnit);

        return skeletonData;
    }

    /// <summary>Name of the closest ancestor (or the node itself) of the node holding <paramref name="meshIndex"/> that is a bone.</summary>
    private static unsafe string? FindRigidBone(Node* node, uint meshIndex, Dictionary<string, uint> bones)
    {
        string? Walk(Node* n, string? nearest)
        {
            string name = n->MName.AsString;
            if (bones.ContainsKey(name)) nearest = name;
            for (uint i = 0; i < n->MNumMeshes; i++)
                if (n->MMeshes[i] == meshIndex) return nearest;
            for (uint i = 0; i < n->MNumChildren; i++)
            {
                var r = Walk(n->MChildren[i], nearest);
                if (r != null) return r;
            }
            return null;
        }
        return Walk(node, null);
    }

    private static unsafe AssimpNodeData ReadNodeHierarchy(Node* node)
    {
        Matrix4x4 transform = Matrix4x4.Transpose(node->MTransformation);

        var nodeData = new AssimpNodeData
        {
            Name = node->MName.AsString,
            Transformation = transform
        };

        for (uint i = 0; i < node->MNumChildren; i++)
        {
            nodeData.Children.Add(ReadNodeHierarchy(node->MChildren[i]));
        }

        return nodeData;
    }

    private unsafe void CreateGpuBuffer<T>(T[] data, BufferUsageFlags usage, out Buffer buffer, out DeviceMemory memory) where T : unmanaged
    {
        if (_device.Handle == 0)
            throw new InvalidOperationException("[Vulkan Error] Attempted to create a Vulkan Buffer before the VkDevice was initialized!");

        ulong bufferSize = (ulong)(sizeof(T) * data.Length);

        BufferCreateInfo bufferInfo = new BufferCreateInfo
        { SType = StructureType.BufferCreateInfo, Size = bufferSize, Usage = usage, SharingMode = SharingMode.Exclusive };

        _vk.CreateBuffer(_device, &bufferInfo, null, out buffer);

        memory = _buffer.AllocateBufferMemory(buffer, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        void* mappedPtr;
        _vk.MapMemory(_device, memory, 0, bufferSize, 0, &mappedPtr);
        fixed (T* ptr = data)
        {
            System.Buffer.MemoryCopy(ptr, mappedPtr, bufferSize, bufferSize);
        }
        _vk.UnmapMemory(_device, memory);
    }

    /// <summary>
    /// Uploads one of many meshes that have the same triangles between other points, while a frame is recorded. Nothing waits for the graphics card: it gets the
    /// mesh ready for the rays as part of that frame, so they may meet it from the next frame on.
    /// </summary>
    /// <param name="vertices">Always as many for the same triangles.</param>
    /// <param name="indices">Always the same array. It is uploaded once and kept.</param>
    /// <param name="cmd">Outside any rendering pass.</param>
    public unsafe uint UploadPatch<T>(T[] vertices, uint[] indices, CommandBuffer cmd) where T : unmanaged
    {
        if (!_patches.TryGetValue(indices, out var pool))
        {
            CreateGpuBuffer(indices, BufferUsageFlags.IndexBufferBit | VulkanPatchPool.Rays, out Buffer buffer, out DeviceMemory memory);
            _patches[indices] = pool = new VulkanPatchPool(_vk, _device, _khrAccel, _buffer, buffer, memory, (uint)indices.Length, (uint)vertices.Length, (uint)sizeof(T));
        }
        uint id = GetNextMeshId();
        _loadedMeshes[id] = pool.Make<T>(vertices, cmd);
        return id;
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
                _buffer
            );
        }

        VulkanMeshAsset meshAsset = new VulkanMeshAsset(_vk, _device, vBuffer, vMemory, iBuffer, iMemory, (uint)indices.Length, blas, blas.DeviceAddress);
        if (vertices is Vertex[] vertexArray)
        {
            ComputeBounds(vertexArray, out Vector3 bc, out float br);
            meshAsset.BoundsCenter = bc;
            meshAsset.BoundsRadius = br;
        }

        uint newId = GetNextMeshId();
        _loadedMeshes[newId] = meshAsset;
        //LogInfo($"Added unique mesh at ID: {newId}");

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
        foreach (var pool in _patches.Values) pool.Dispose();
        _patches.Clear();
        _pathToId.Clear();
        _freeMeshIds.Clear();
    }
}
