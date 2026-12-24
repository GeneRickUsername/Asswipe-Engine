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
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Systems.Physics;
using BepuPhysics;

namespace Asswipe.Client.Systems.Blocks;

/// <summary>
/// Draws block grids and makes them solid. Each chunk is one mesh, and one more for its glass, on entities of their own that only this machine has, and a
/// few static boxes that belong to the grid. Only a chunk that changed is built again.
/// </summary>
public sealed class BlockGridViewSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -140;

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();

    private sealed class Model
    {
        public readonly List<Vertex> Vertices = new();
        public readonly List<uint> Indices = new();
    }

    private sealed class ChunkView
    {
        public Entity Grid;
        public int Revision;
        public (Silk.NET.Maths.Vector3D<double> Position, Quaternion Rotation) Place;
        public readonly List<(Entity Drawn, uint Mesh)> Drawn = new();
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
            var place = (t.Position, Quaternion.Normalize(t.Rotation));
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

    private ChunkView Build(Entity grid, BlockGrid blocks, BlockChunk chunk, (Silk.NET.Maths.Vector3D<double> Position, Quaternion Rotation) place)
    {
        var view = new ChunkView { Grid = grid, Revision = chunk.Revision, Place = place, Seen = true };
        var (solid, panes) = (new Model(), new Model());
        var boxes = BlockBoxes.Build(blocks, chunk, Core.Blocks);
        var colors = boxes.Where(b => b.Visible && b.Glass).Select(b => b.Color).Distinct().ToList(); // of the glass, one material slot each
        foreach (var box in boxes)
        {
            Vector3 center = (box.Min + box.Max) * 0.5f, size = box.Max - box.Min;
            if (box.Collide)
            {
                var handle = _bepu.AddStaticBox(place.Position + Vector3.Transform(center, place.Rotation).ToDouble(), place.Rotation, size);
                _bepu.SetStaticOwner(handle, grid);
                view.Statics.Add(handle);
            }
            if (!box.Visible) continue;
            var (cube, faces) = MapBrushSystem.BuildCube(box.Color);
            var slot = box.Glass ? Vertex.SlotUv(colors.IndexOf(box.Color), colors.Count) : Vector2.Zero;
            var model = box.Glass ? panes : solid;
            uint first = (uint)model.Vertices.Count;
            foreach (var v in cube)
                model.Vertices.Add(v with { Position = center + v.Position * size, UV1 = slot, Color = box.Glass ? Vector4.One : v.Color });
            foreach (uint i in faces) model.Indices.Add(first + i);
        }

        Draw(view, solid);
        if (Draw(view, panes) is { } glass)
            AddComponent(glass, new MaterialComponent { Slots = colors.Select(c => new MaterialSlot(SurfaceMaterial.Glass, new Vector3(c.X, c.Y, c.Z), Vector3.Zero, Vector3.Zero)).ToList() });
        return view;
    }

    private Entity? Draw(ChunkView view, Model model)
    {
        if (model.Indices.Count == 0) return null;
        uint mesh = _meshes.UploadDynamicMesh(model.Vertices.ToArray(), model.Indices.ToArray());
        if (mesh == 0) return null;
        var drawn = SpawnEntity();
        AddComponent(drawn, new TransformComponent { Position = view.Place.Position, Rotation = view.Place.Rotation });
        AddComponent(drawn, new TransformDirtyComponent());
        AddComponent(drawn, new RenderMeshComponent { MeshId = mesh });
        view.Drawn.Add((drawn, mesh));
        return drawn;
    }

    private void Drop(ChunkView view)
    {
        foreach (var handle in view.Statics) _bepu.RemoveStatic(handle);
        view.Statics.Clear();
        foreach (var (drawn, mesh) in view.Drawn)
        {
            if (SkeletonHierarchy.IsAlive(drawn)) DespawnEntity(drawn);
            _meshes.UnloadMesh(mesh);
        }
        view.Drawn.Clear();
    }
}
