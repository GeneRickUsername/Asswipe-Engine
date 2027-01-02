using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Engine;
using Asswipe.Systems.Physics;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Craft;

/// <summary>
/// Builds and updates live Vulkan solid + refractive glass meshes and BepuPhysics oriented slab colliders for every
/// <see cref="HullCageComponent"/> and <see cref="FrameGraphComponent"/> whenever its revision or transform changes.
/// Replaces voxel <c>BlockGridViewSystem</c> with continuous hollow shells, uniform metric UV2 detail, and UV1 material painting.
/// </summary>
public sealed class CraftMeshSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -139;

    private static readonly QueryDescription HullQuery = new QueryDescription().WithAll<HullCageComponent, TransformComponent>();
    private static readonly QueryDescription FrameQuery = new QueryDescription().WithAll<FrameGraphComponent, TransformComponent>();
    private static readonly QueryDescription TrackQuery = new QueryDescription().WithAll<TrackAssemblyComponent, TransformComponent>();
    private static readonly QueryDescription WheelQuery = new QueryDescription().WithAll<WheelAssemblyComponent, TransformComponent>();
    private static readonly QueryDescription WingQuery = new QueryDescription().WithAll<WingAssemblyComponent, TransformComponent>();
    private static readonly QueryDescription PipeQuery = new QueryDescription().WithAll<ContinuousPipeGraphComponent, TransformComponent>();

    private enum ViewKind : byte { Hull, Frame, Track, Wheel, Wing, Pipe }

    private sealed class BuiltView
    {
        public int Revision;
        public Vector3D<double> Position;
        public Quaternion Rotation;
        public Vector3 Scale;
        public readonly List<(Entity Drawn, uint Mesh)> Drawn = new();
        public readonly List<StaticHandle> Statics = new();
        public bool Seen;
    }

    private readonly Dictionary<(Entity, ViewKind), BuiltView> _views = new();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        foreach (var v in _views.Values) v.Seen = false;

        _scratch.Clear();
        Core.World.Query(in HullQuery, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            ref var comp = ref e.Get<HullCageComponent>();
            var cage = CraftDesign.ResolveHull(ref comp);
            if (cage == null) continue;
            var t = e.Get<TransformComponent>();
            var scl = t.Scale == default ? Vector3.One : t.Scale;
            Sync(e, ViewKind.Hull, cage.Revision, t.Position, NormalizeOrId(t.Rotation), scl, comp.Collide,
                slots => HullCageMesher.SharedMesh(cage, slots));
        }

        _scratch.Clear();
        Core.World.Query(in FrameQuery, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            ref var comp = ref e.Get<FrameGraphComponent>();
            var graph = CraftDesign.ResolveFrame(ref comp);
            if (graph == null) continue;
            var t = e.Get<TransformComponent>();
            var scl = t.Scale == default ? Vector3.One : t.Scale;
            Sync(e, ViewKind.Frame, graph.Revision, t.Position, NormalizeOrId(t.Rotation), scl, comp.Collide,
                slots => graph.BuildMesh(slots));
        }

        _scratch.Clear();
        Core.World.Query(in TrackQuery, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            ref var comp = ref e.Get<TrackAssemblyComponent>();
            var track = comp.Resolve();
            var t = e.Get<TransformComponent>();
            var scl = t.Scale == default ? Vector3.One : t.Scale;
            Sync(e, ViewKind.Track, track.Revision, t.Position, NormalizeOrId(t.Rotation), scl, comp.Collide,
                slots => track.BuildMesh(slots));
        }

        _scratch.Clear();
        Core.World.Query(in WheelQuery, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            ref var comp = ref e.Get<WheelAssemblyComponent>();
            var wheel = comp.Resolve();
            var t = e.Get<TransformComponent>();
            var scl = t.Scale == default ? Vector3.One : t.Scale;
            Sync(e, ViewKind.Wheel, wheel.Revision, t.Position, NormalizeOrId(t.Rotation), scl, comp.Collide,
                slots => wheel.BuildMesh(slots));
        }

        _scratch.Clear();
        Core.World.Query(in WingQuery, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            ref var comp = ref e.Get<WingAssemblyComponent>();
            var wing = comp.Resolve();
            var t = e.Get<TransformComponent>();
            var scl = t.Scale == default ? Vector3.One : t.Scale;
            Sync(e, ViewKind.Wing, wing.Revision, t.Position, NormalizeOrId(t.Rotation), scl, comp.Collide,
                slots => wing.BuildMesh(slots));
        }

        _scratch.Clear();
        Core.World.Query(in PipeQuery, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            ref var comp = ref e.Get<ContinuousPipeGraphComponent>();
            var pipeGraph = comp.Graph;
            if (pipeGraph == null) continue;
            var t = e.Get<TransformComponent>();
            var scl = t.Scale == default ? Vector3.One : t.Scale;
            Sync(e, ViewKind.Pipe, pipeGraph.Revision, t.Position, NormalizeOrId(t.Rotation), scl, comp.Collide,
                slots => pipeGraph.BuildMesh(slots));
        }

        foreach (var (key, view) in _views.Where(kv => !kv.Value.Seen).ToList())
        {
            Drop(view);
            _views.Remove(key);
        }
    }

    private void Sync(Entity owner, ViewKind kind, int revision, Vector3D<double> pos, Quaternion rot, Vector3 scale, bool collide, Func<int, CraftMeshData> build)
    {
        var key = (owner, kind);
        if (_views.TryGetValue(key, out var existing))
        {
            existing.Seen = true;
            if (existing.Revision == revision && existing.Position == pos && existing.Rotation == rot && existing.Scale == scale)
                return;
            // Fast path: transform-only move updates child drawn entities & colliders cleanly
            Drop(existing);
        }

        int slotCount = owner.Has<MaterialComponent>() && owner.Get<MaterialComponent>().Slots is { Count: > 0 } sl ? sl.Count : HullMaterials.Paints.Length;
        var meshData = build(slotCount);
        var view = new BuiltView { Revision = revision, Position = pos, Rotation = rot, Scale = scale, Seen = true };

        if (collide)
        {
            Vector3 absScale = Vector3.Max(Vector3.Abs(scale), new Vector3(0.05f));
            for (int i = 0; i < meshData.Colliders.Count; i++)
            {
                var slab = meshData.Colliders[i];
                var worldCenter = pos + Vector3.Transform(slab.Center * scale, rot).ToDouble();
                var worldRot = Quaternion.Normalize(Quaternion.Concatenate(slab.Rotation, rot));
                var handle = _bepu.AddStaticBox(worldCenter, worldRot, slab.Size * absScale);
                _bepu.SetStaticOwner(handle, owner);
                view.Statics.Add(handle);
            }
        }

        if (meshData.SolidIndices.Count > 0)
        {
            var drawn = UploadSubmesh(view, owner, pos, rot, scale, meshData.SolidVertices, meshData.SolidIndices, isGlass: false);
            if (drawn != Entity.Null) AddComponent(drawn, MaterialsOf(owner));
        }

        if (meshData.GlassIndices.Count > 0)
        {
            var glass = UploadSubmesh(view, owner, pos, rot, scale, meshData.GlassVertices, meshData.GlassIndices, isGlass: true);
            if (glass != Entity.Null)
                AddComponent(glass, new MaterialComponent
                {
                    Slots = [new MaterialSlot(SurfaceMaterial.Glass, new Vector3(0.55f, 0.78f, 0.85f), Vector3.Zero, Vector3.Zero)]
                });
        }

        _views[key] = view;
    }

    private Entity UploadSubmesh(BuiltView view, Entity owner, Vector3D<double> pos, Quaternion rot, Vector3 scale,
        List<CraftMeshVertex> srcVerts, List<uint> indices, bool isGlass)
    {
        uint meshId = _meshes.UploadDynamicMesh(ToVertices(srcVerts, isGlass), indices.ToArray());
        if (meshId == 0) return Entity.Null;

        var drawn = SpawnEntity();
        AddComponent(drawn, new TransformComponent { Position = pos, Rotation = rot, Scale = scale });
        AddComponent(drawn, new TransformDirtyComponent());
        AddComponent(drawn, new RenderMeshComponent { MeshId = meshId });
        view.Drawn.Add((drawn, meshId));
        return drawn;
    }

    /// <summary>The materials that an entity was given, or the usual ones.</summary>
    internal static MaterialComponent MaterialsOf(Entity owner) =>
        owner.Has<MaterialComponent>() && owner.Get<MaterialComponent>().Slots is { Count: > 0 } own ? new MaterialComponent { Slots = own.ToList() } : DefaultCraftMaterials();

    internal static Vertex[] ToVertices(List<CraftMeshVertex> srcVerts, bool isGlass)
    {
        var verts = new Vertex[srcVerts.Count];
        for (int i = 0; i < srcVerts.Count; i++)
        {
            var s = srcVerts[i];
            verts[i] = new Vertex
            {
                Position = s.Position,
                Normal = s.Normal,
                TexCoord = s.UV0,
                Color = isGlass ? Vector4.One : s.Color,
                UV1 = s.UV1,
                UV2 = s.UV2
            };
        }
        return verts;
    }

    /// <summary>In the order of <see cref="HullMaterials.Paints"/>.</summary>
    private static MaterialComponent DefaultCraftMaterials() => new()
    {
        Slots =
        [
            // 0: SteelPlate (olive drab RHA)
            new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.28f, 0.31f, 0.24f), new Vector3(0.20f, 0.22f, 0.17f), new Vector3(0.14f, 0.11f, 0.08f)) { Dirty = 0.15f, Damage = 0.10f },
            // 1: CastArmor (pitted olive/grey cast steel)
            new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.24f, 0.27f, 0.21f), new Vector3(0.17f, 0.19f, 0.15f), new Vector3(0.12f, 0.10f, 0.08f)) { Dirty = 0.22f, Damage = 0.18f },
            // 2: AluminumSkin (aircraft brushed aluminum)
            new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.62f, 0.65f, 0.69f), new Vector3(0.46f, 0.49f, 0.53f), new Vector3(0.28f, 0.30f, 0.33f)) { Dirty = 0.08f, Damage = 0.05f },
            // 3: Composite (naval / aero slate)
            new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.32f, 0.38f, 0.44f), new Vector3(0.22f, 0.27f, 0.32f), new Vector3(0.15f, 0.17f, 0.20f)) { Dirty = 0.12f, Damage = 0.08f },
            // 4: WoodDeck (marine teak / timber)
            new MaterialSlot(SurfaceMaterial.Wood,  new Vector3(0.44f, 0.29f, 0.15f), new Vector3(0.34f, 0.21f, 0.11f), new Vector3(0.23f, 0.15f, 0.07f)) { Dirty = 0.14f, Damage = 0.06f },
            // 5: DarkIron (structural chassis / tracks / gun metal)
            new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.17f, 0.19f, 0.22f), new Vector3(0.12f, 0.13f, 0.15f), new Vector3(0.16f, 0.09f, 0.06f)) { Dirty = 0.25f, Damage = 0.20f },
            // 6: White paint (deckhouses)
            new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.78f, 0.78f, 0.74f), new Vector3(0.70f, 0.70f, 0.66f), new Vector3(0.58f, 0.54f, 0.48f)) { Dirty = 0.06f, Damage = 0.02f },
            // 7: Red lead paint
            new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.48f, 0.09f, 0.06f), new Vector3(0.36f, 0.07f, 0.05f), new Vector3(0.20f, 0.11f, 0.08f)) { Dirty = 0.12f, Damage = 0.06f },
            // 8: Brass
            new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.72f, 0.53f, 0.22f), new Vector3(0.56f, 0.40f, 0.16f), new Vector3(0.30f, 0.24f, 0.12f)) { Dirty = 0.10f, Damage = 0.03f }
        ]
    };

    private void Drop(BuiltView view)
    {
        foreach (var h in view.Statics) _bepu.RemoveStatic(h);
        view.Statics.Clear();
        foreach (var (drawn, mesh) in view.Drawn)
        {
            if (SkeletonHierarchy.IsAlive(drawn)) DespawnEntity(drawn);
            _meshes.UnloadMesh(mesh);
        }
        view.Drawn.Clear();
    }

    private static Quaternion NormalizeOrId(Quaternion q) => q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
}
