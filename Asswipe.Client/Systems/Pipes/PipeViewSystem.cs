using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Maps;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Pipes;
using Asswipe.Shared.Systems.Pipes;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Pipes;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Pipes;

/// <summary>Draws the pipes of each grid as one mesh, on an entity of its own that only this machine has. They stop nobody.</summary>
public sealed class PipeViewSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private PipeSystem _pipes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -139;

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<PipeGridComponent, TransformComponent>();

    private sealed class View
    {
        public int Revision;
        public TransformComponent Place;
        public Entity Drawn = Entity.Null;
        public uint Mesh;
    }

    private readonly Dictionary<PipeGrid, View> _views = new();
    private readonly List<Entity> _scratch = new();
    private readonly HashSet<PipeGrid> _seen = new();

    /// <summary>Grids with pipes drawn (tests).</summary>
    public int DrawnCount => _views.Values.Count(v => v.Mesh != 0);

    public override void Update(float deltaTime)
    {
        _seen.Clear();
        _scratch.Clear();
        Core.World.Query(in Grids, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (e.Get<PipeGridComponent>().Grid is not { } grid) continue;
            var place = e.Get<TransformComponent>();
            _seen.Add(grid);
            if (_views.TryGetValue(grid, out var view))
            {
                if (view.Revision == grid.Revision && view.Place.Position == place.Position && view.Place.Rotation == place.Rotation) continue;
                Drop(view);
            }
            _views[grid] = Build(grid, place);
        }
        foreach (var (grid, view) in _views.Where(v => !_seen.Contains(v.Key)).ToList())
        {
            Drop(view);
            _views.Remove(grid);
        }
    }

    private View Build(PipeGrid grid, in TransformComponent place)
    {
        var view = new View { Revision = grid.Revision, Place = place };
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        void Box(Vector3 center, Vector3 size, Vector4 color)
        {
            var (cube, faces) = MapBrushSystem.BuildCube(color);
            uint first = (uint)vertices.Count;
            foreach (var v in cube) vertices.Add(v with { Position = center + v.Position * size });
            foreach (uint i in faces) indices.Add(first + i);
        }

        foreach (var part in grid.Parts)
        {
            if (_pipes.Find(part.Part) is not { } kind) continue;
            Vector3 center = part.Cell.Center + kind.Offset;
            Box(center, new Vector3(kind.BodySize), kind.Color);
            for (int s = 0; s < BlockSides.Count; s++)
            {
                if (!part.HasEnd((BlockSide)s)) continue;
                // To the middle of the cell's side, where the next one starts.
                Vector3 way = ((BlockSide)s).Normal();
                Box(center + way * 0.25f, Vector3.Abs(way) * 0.5f + (Vector3.One - Vector3.Abs(way)) * kind.Width, kind.Color);
            }
        }
        if (vertices.Count == 0) return view;
        view.Mesh = _meshes.UploadDynamicMesh(vertices.ToArray(), indices.ToArray());
        if (view.Mesh == 0) return view;
        view.Drawn = SpawnEntity();
        AddComponent(view.Drawn, new TransformComponent { Position = place.Position, Rotation = Quaternion.Normalize(place.Rotation) });
        AddComponent(view.Drawn, new TransformDirtyComponent());
        AddComponent(view.Drawn, new RenderMeshComponent { MeshId = view.Mesh });
        return view;
    }

    private void Drop(View view)
    {
        if (SkeletonHierarchy.IsAlive(view.Drawn)) DespawnEntity(view.Drawn);
        if (view.Mesh != 0) _meshes.UnloadMesh(view.Mesh);
        view.Mesh = 0;
    }
}
