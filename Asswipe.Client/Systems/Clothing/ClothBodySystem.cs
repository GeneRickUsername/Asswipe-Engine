using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Clothing;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;

namespace Asswipe.Client.Systems.Clothing;

/// <summary>Knows the bodies that clothes are cut for, each worked out once.</summary>
public sealed class ClothBodySystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;

    private readonly Dictionary<uint, (VulkanMeshAsset? Asset, ClothBody? Body)> _bodies = new();
    private readonly Dictionary<ClothBody, int> _keys = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Entity, Entity> _skins = new();
    private readonly List<Entity> _subtree = new();
    private ClothBody? _nobody;
    private bool _nobodyMade;

    public override void Update(float deltaTime) { }

    /// <summary>The entity with the skin of a character, and its mesh.</summary>
    public bool TrySkin(Entity wearer, out Entity skin, out uint mesh)
    {
        if (!_skins.TryGetValue(wearer, out skin) || !IsSkin(skin, out mesh))
        {
            _skins.Remove(wearer);
            _subtree.Clear();
            SkeletonHierarchy.CollectSubtree(wearer, _subtree, includeRoot: true, bonesOnly: false);
            mesh = 0;
            skin = _subtree.FirstOrDefault(e => IsSkin(e, out _), Entity.Null);
            if (skin == Entity.Null || !IsSkin(skin, out mesh)) return false;
            if (_skins.Count > 512) _skins.Clear();
            _skins[wearer] = skin;
        }
        return true;
    }

    private bool IsSkin(Entity e, out uint mesh)
    {
        mesh = 0;
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<RenderMeshComponent>() || !e.Has<SkinnedMeshComponent>() || !e.Has<SkeletonComponent>()) return false;
        mesh = e.Get<RenderMeshComponent>().MeshId;
        return _meshes.GetMesh(mesh) is { SkinSourceVertices.Length: > 0, SkinSourceIndices.Length: >= 3, SkeletonData: not null };
    }

    /// <summary>The body of a mesh. Null for one that no clothes are made for.</summary>
    public ClothBody? Of(uint mesh)
    {
        var asset = _meshes.GetMesh(mesh);
        if (asset == null) return null;
        if (_bodies.TryGetValue(mesh, out var known) && ReferenceEquals(known.Asset, asset)) return known.Body;
        var body = asset is { SkinSourceVertices: { } vertices, SkinSourceIndices: { } indices, SkeletonData: { } bones }
            ? Measure(vertices, indices, bones) : null;
        _bodies[mesh] = (asset, body);
        return body;
    }

    /// <summary>The body that clothes are cut for when nobody wears them.</summary>
    public ClothBody? Nobody()
    {
        if (_nobodyMade) return _nobody;
        _nobodyMade = true;
        if (Proto.TryIndex<ClothFitPrototype>(ClothFitPrototype.DefaultId) is not { } fit) return null;
        try
        {
            var mesh = CreatureMesh.IdIn(fit.Body) is { } creature ? CreatureMesh.Build(creature, Proto, path => _meshes.ReadFile(path)) : _meshes.ReadFile(fit.Body);
            if (mesh.Skeleton != null) _nobody = Measure(mesh.Vertices, mesh.Indices, mesh.Skeleton);
        }
        catch (Exception ex)
        {
            LogError($"No clothes can be laid out: {ex.Message}");
        }
        return _nobody;
    }

    private ClothBody? Measure(Graphics.Buffers.Vertex[] vertices, uint[] indices, AssimpSkeletonData bones)
    {
        foreach (var fit in Proto.EnumeratePrototypes<ClothFitPrototype>())
            if (ClothBody.From(vertices, indices, bones, fit) is { } body)
            {
                _keys[body] = _keys.Count;
                return body;
            }
        return null;
    }

    public int KeyOf(ClothBody body) => _keys[body];

    /// <summary>A mesh of cloth, or 0 if it has no triangles. Who gets it gives it back with <see cref="VulkanMeshManager.UnloadMesh"/>.</summary>
    public uint MeshOf(string key, Func<MeshData> make)
    {
        try { return _meshes.GetOrMake(key, () => make() is { Indices.Length: > 0 } mesh ? mesh : throw new NothingCoveredException()); }
        catch (NothingCoveredException) { return 0; }
    }

    private sealed class NothingCoveredException : Exception;
}
