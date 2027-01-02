using Asswipe.Shared.Data.Spills;
using System.Numerics;
using Silk.NET.Maths;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Ray casts against the <see cref="MapBrushComponent"/> boxes, machine/chair boxes, continuous <see cref="HullCageComponent"/>
/// shells, and <see cref="FrameGraphComponent"/> structural frames of the loaded map.
/// </summary>
public sealed class MapCollisionQuery : IWorldQuery
{
    private static readonly QueryDescription Brushes = new QueryDescription().WithAll<MapBrushComponent, TransformComponent>();
    private static readonly QueryDescription Hulls = new QueryDescription().WithAll<HullCageComponent, TransformComponent>();
    private static readonly QueryDescription Frames = new QueryDescription().WithAll<FrameGraphComponent, TransformComponent>();
    private readonly World _world;
    private readonly PileMap? _piles;

    public MapCollisionQuery(World world, PileMap? piles = null)
    {
        _piles = piles;
        _world = world;
    }

    private readonly record struct Solid(Vector3D<double> Center, Quaternion Rotation, Vector3 Half, Entity Entity);

    private PatchedBoxTree<Solid>? _tree;
    private int _seen;
    private bool _looked;

    /// <summary>
    /// Keep the map's boxes in a tree, and look at most once after each <see cref="Look"/> whether they have changed. Without
    /// it every ray goes through all of them.
    /// </summary>
    public bool Remembers { get; set; }

    /// <summary>The ground of planets.</summary>
    public Func<IGroundQuery?>? Ground { get; init; }

    /// <summary>Time has passed, so boxes may have moved.</summary>
    public void Look() => _looked = false;

    private PatchedBoxTree<Solid> Tree()
    {
        if (_tree != null && _looked) return _tree;
        _looked = true;
        var hash = new HashCode();
        _world.Query(in Brushes, (Entity e, ref MapBrushComponent b, ref TransformComponent t) =>
        {
            if (b.Collide) hash.Add(HashCode.Combine(e.Id, t.Position, t.Rotation, b.Size));
        });
        MachineSolid.Each(_world, (e, center, turn, half) => hash.Add(HashCode.Combine(e.Id, center, turn, half)));
        _world.Query(in Hulls, (Entity e, ref HullCageComponent h, ref TransformComponent t) =>
        {
            if (h.Collide && h.Cage != null) hash.Add(HashCode.Combine(e.Id, t.Position, t.Rotation, h.Cage.Revision));
        });
        _world.Query(in Frames, (Entity e, ref FrameGraphComponent f, ref TransformComponent t) =>
        {
            if (f.Collide && f.Graph != null) hash.Add(HashCode.Combine(e.Id, t.Position, t.Rotation, f.Graph.Revision));
        });
        int now = hash.ToHashCode();
        if (_tree != null && now == _seen) return _tree;
        _seen = now;
        var solids = new List<(Vector3D<double>, Vector3, Solid)>();
        void Add(Entity e, Vector3D<double> center, Quaternion turn, Vector3 half)
        {
            // The box around a turned box.
            Vector3 around = Vector3.Abs(Vector3.Transform(new Vector3(half.X, 0f, 0f), turn)) + Vector3.Abs(Vector3.Transform(new Vector3(0f, half.Y, 0f), turn))
                             + Vector3.Abs(Vector3.Transform(new Vector3(0f, 0f, half.Z), turn));
            solids.Add((center, around, new Solid(center, turn, half, e)));
        }
        _world.Query(in Brushes, (Entity e, ref MapBrushComponent b, ref TransformComponent t) =>
        {
            if (b.Collide) Add(e, t.Position, t.Rotation, b.Size * 0.5f);
        });
        MachineSolid.Each(_world, Add);
        _world.Query(in Hulls, (Entity e, ref HullCageComponent h, ref TransformComponent t) =>
        {
            if (!h.Collide) return;
            var cage = CraftDesign.ResolveHull(ref h);
            if (cage == null) return;
            var rot = t.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(t.Rotation) : Quaternion.Identity;
            var scl = t.Scale == default ? Vector3.One : t.Scale;
            var absScl = Vector3.Max(Vector3.Abs(scl), new Vector3(0.05f));
            var mesh = HullCageMesher.SharedMesh(cage);
            foreach (var slab in mesh.Colliders)
                Add(e, t.Position + Vector3.Transform(slab.Center * scl, rot).ToDouble(), Quaternion.Normalize(Quaternion.Concatenate(slab.Rotation, rot)), slab.Size * absScl * 0.5f);
        });
        _world.Query(in Frames, (Entity e, ref FrameGraphComponent f, ref TransformComponent t) =>
        {
            if (!f.Collide) return;
            var graph = CraftDesign.ResolveFrame(ref f);
            if (graph == null) return;
            var rot = t.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(t.Rotation) : Quaternion.Identity;
            var scl = t.Scale == default ? Vector3.One : t.Scale;
            var absScl = Vector3.Max(Vector3.Abs(scl), new Vector3(0.05f));
            var mesh = graph.BuildMesh();
            foreach (var slab in mesh.Colliders)
                Add(e, t.Position + Vector3.Transform(slab.Center * scl, rot).ToDouble(), Quaternion.Normalize(Quaternion.Concatenate(slab.Rotation, rot)), slab.Size * absScl * 0.5f);
        });
        return _tree = new PatchedBoxTree<Solid>(solids);
    }

    public bool RaycastWorld(Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit)
    {
        bool found = RaycastUnderPiles(origin, direction, maxDistance, out hit);
        if (_piles == null || _piles.Grids.Count == 0 || maxDistance <= 0f || direction.LengthSquared() < 1e-12f) return found;
        Vector3 dir = Vector3.Normalize(direction);
        foreach (var (grid, solids) in _piles.Grids)
        {
            var (from, along, turn) = (origin.ToFloat(), dir, Quaternion.Identity);
            if (grid != Entity.Null)
            {
                if (!_world.IsAlive(grid) || !_world.Has<TransformComponent>(grid)) continue;
                var t = _world.Get<TransformComponent>(grid);
                turn = t.Rotation;
                (from, along) = (Vector3.Transform((origin - t.Position).ToFloat(), Quaternion.Inverse(turn)), Vector3.Transform(dir, Quaternion.Inverse(turn)));
            }
            if (!solids.Raycast(from, along, found ? hit.Distance : maxDistance, out float d, out var n)) continue;
            hit = new WorldHit { Distance = d, Normal = Vector3.Transform(n, turn), Surface = grid };
            found = true;
        }
        return found;
    }

    public bool RaycastUnderPiles(Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit)
    {
        hit = default;
        if (maxDistance <= 0f || direction.LengthSquared() < 1e-12f) return false;
        Vector3 dir = Vector3.Normalize(direction);
        float best = maxDistance;
        Vector3 bestNormal = Vector3.Zero;
        bool found = false;
        Entity surface = Entity.Null;
        if (Remembers) Tree().Cast(origin, dir, best, (solid, remaining) =>
        {
            if (MapMath.RayBox(Vector3.Zero, dir, (solid.Center - origin).ToFloat(), solid.Rotation, solid.Half, best, out float d, out Vector3 n) && d <= best)
                (best, bestNormal, found, surface) = (d, n, true, solid.Entity);
            return best;
        });
        else
        {
            void Try(Entity e, Vector3D<double> center, Quaternion turn, Vector3 half)
            {
                if (MapMath.RayBox(Vector3.Zero, dir, (center - origin).ToFloat(), turn, half, best, out float d, out Vector3 n) && d <= best)
                    (best, bestNormal, found, surface) = (d, n, true, e);
            }
            _world.Query(in Brushes, (Entity e, ref MapBrushComponent b, ref TransformComponent t) =>
            {
                if (b.Collide) Try(e, t.Position, t.Rotation, b.Size * 0.5f);
            });
            MachineSolid.Each(_world, Try);
        }
        if (Ground?.Invoke() is { } ground && ground.Raycast(origin, dir, best, out var below)) (best, bestNormal, found, surface) = (below.Distance, below.Normal, true, Entity.Null);
        if (!found) return false;
        hit = new WorldHit { Distance = best, Normal = bestNormal, Surface = surface };
        return true;
    }
}

