using Asswipe.Client.Components.Graphics;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Systems.Physics;
using BepuPhysics;

namespace Asswipe.Client.Systems.Blocks;

/// <summary>
/// Draws block grids and makes them solid. Each chunk is one mesh, on an entity of its own that only this machine has, and a
/// few static boxes that belong to the grid. Only a chunk that changed is built again.
/// </summary>
public sealed class BlockGridViewSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -140;

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();

    private sealed class ChunkView
    {
        public Entity Grid;
        public int Revision;
        public (Vector3 Position, Quaternion Rotation) Place;
        public Entity Drawn = Entity.Null;
        public uint Mesh;
        public readonly List<StaticHandle> Statics = new();
        public bool Seen;
    }

    private readonly Dictionary<BlockChunk, ChunkView> _views = new();
    private readonly List<Entity> _scratch = new();

    public int ChunkCount => _views.Count;
    public int StaticCount => _views.Values.Sum(v => v.Statics.Count);

    public override void Update(float deltaTime)
    {
        foreach (var view in _views.Values) view.Seen = false;
        _scratch.Clear();
        Core.World.Query(in Grids, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            var grid = e.Get<BlockGridComponent>().Grid;
            if (grid == null) continue;
            var t = e.Get<TransformComponent>();
            var place = (t.Position.ToFloat(), Quaternion.Normalize(t.Rotation));
            foreach (var chunk in grid.Chunks)
            {
                if (_views.TryGetValue(chunk, out var view))
                {
                    view.Seen = true;
                    if (view.Revision == chunk.Revision && view.Place == place) continue;
                    Drop(view);
                }
                _views[chunk] = Build(e, grid, chunk, place);
            }
        }

        foreach (var (chunk, view) in _views.Where(v => !v.Value.Seen).ToList())
        {
            Drop(view);
            _views.Remove(chunk);
        }
    }

    private ChunkView Build(Entity grid, BlockGrid blocks, BlockChunk chunk, (Vector3 Position, Quaternion Rotation) place)
    {
        var view = new ChunkView { Grid = grid, Revision = chunk.Revision, Place = place, Seen = true };
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        foreach (var box in BlockBoxes.Build(blocks, chunk, Core.Blocks))
        {
            Vector3 center = (box.Min + box.Max) * 0.5f, size = box.Max - box.Min;
            if (box.Collide)
            {
                var handle = _bepu.AddStaticBox(place.Position + Vector3.Transform(center, place.Rotation), place.Rotation, size);
                _bepu.SetStaticOwner(handle, grid);
                view.Statics.Add(handle);
            }
            if (!box.Visible) continue;
            var (cube, faces) = MapBrushSystem.BuildCube(box.Color);
            uint first = (uint)vertices.Count;
            foreach (var v in cube) vertices.Add(v with { Position = center + v.Position * size });
            foreach (uint i in faces) indices.Add(first + i);
        }

        view.Mesh = _meshes.UploadDynamicMesh(vertices.ToArray(), indices.ToArray());
        if (view.Mesh == 0) return view;
        view.Drawn = SpawnEntity();
        AddComponent(view.Drawn, new TransformComponent { Position = place.Position.ToDouble(), Rotation = place.Rotation });
        AddComponent(view.Drawn, new TransformDirtyComponent());
        AddComponent(view.Drawn, new StillMeshComponent());
        AddComponent(view.Drawn, new RenderMeshComponent { MeshId = view.Mesh });
        return view;
    }

    private void Drop(ChunkView view)
    {
        foreach (var handle in view.Statics) _bepu.RemoveStatic(handle);
        view.Statics.Clear();
        if (SkeletonHierarchy.IsAlive(view.Drawn)) DespawnEntity(view.Drawn);
        if (view.Mesh != 0) _meshes.UnloadMesh(view.Mesh);
        view.Mesh = 0;
    }
}
