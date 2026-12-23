using Asswipe.Shared.Data.Spills;
using System.Numerics;
using Silk.NET.Maths;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Ray casts against the <see cref="MapBrushComponent"/> boxes of the loaded map, the boxes of machines (oriented boxes, analytic) and block grids. The server's
/// world; on the client <c>BepuPhysicsSystem</c> replaces it with its statics, which include the same boxes plus terrain.
/// </summary>
public sealed class MapCollisionQuery : IWorldQuery
{
    private static readonly QueryDescription Brushes = new QueryDescription().WithAll<MapBrushComponent, TransformComponent>();
    private static readonly QueryDescription Machines = new QueryDescription().WithAll<MachineComponent, TransformComponent>();
    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();
    private readonly World _world;
    private readonly BlockCatalog _blocks;
    private readonly PileMap? _piles;

    public MapCollisionQuery(World world, BlockCatalog blocks, PileMap? piles = null)
    {
        _piles = piles;
        _world = world;
        _blocks = blocks;
    }

    private readonly record struct Solid(Vector3D<double> Center, Quaternion Rotation, Vector3 Half, Entity Entity);

    /// <summary>What a float is off by at most as far out as there are spaces (m). The tree only says which boxes to look at.</summary>
    private const float Rounding = 4e-3f;

    private BoxTree<Solid>? _tree;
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

    private BoxTree<Solid> Tree()
    {
        if (_tree != null && _looked) return _tree;
        _looked = true;
        var hash = new HashCode();
        _world.Query(in Brushes, (Entity e, ref MapBrushComponent b, ref TransformComponent t) =>
        {
            if (b.Collide) hash.Add(HashCode.Combine(e.Id, t.Position, t.Rotation, b.Size));
        });
        _world.Query(in Machines, (Entity e, ref MachineComponent m, ref TransformComponent t) =>
        {
            if (MachineSolid.TryBox(t, m, out var center, out var half)) hash.Add(HashCode.Combine(e.Id, center, t.Rotation, half));
        });
        int now = hash.ToHashCode();
        if (_tree != null && now == _seen) return _tree;
        _seen = now;
        var solids = new List<(Vector3, Vector3, Solid)>();
        void Add(Entity e, Vector3D<double> center, Quaternion turn, Vector3 half)
        {
            // The box around a turned box, and a little more for rounding.
            Vector3 around = Vector3.Abs(Vector3.Transform(new Vector3(half.X, 0f, 0f), turn)) + Vector3.Abs(Vector3.Transform(new Vector3(0f, half.Y, 0f), turn))
                             + Vector3.Abs(Vector3.Transform(new Vector3(0f, 0f, half.Z), turn)) + new Vector3(Rounding);
            solids.Add((center.ToFloat() - around, center.ToFloat() + around, new Solid(center, turn, half, e)));
        }
        _world.Query(in Brushes, (Entity e, ref MapBrushComponent b, ref TransformComponent t) =>
        {
            if (b.Collide) Add(e, t.Position, t.Rotation, b.Size * 0.5f);
        });
        _world.Query(in Machines, (Entity e, ref MachineComponent m, ref TransformComponent t) =>
        {
            if (MachineSolid.TryBox(t, m, out var center, out var half)) Add(e, center, t.Rotation, half);
        });
        return _tree = new BoxTree<Solid>(solids);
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
                (from, along) = (BlockGridSystem.ToGrid(t, origin), Vector3.Transform(dir, Quaternion.Inverse(turn)));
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
        if (Remembers) Tree().Cast(origin.ToFloat(), dir, best, (solid, _) =>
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
            _world.Query(in Machines, (Entity e, ref MachineComponent m, ref TransformComponent t) =>
            {
                if (MachineSolid.TryBox(t, m, out var center, out var half)) Try(e, center, t.Rotation, half);
            });
        }
        _world.Query(in Grids, (Entity e, ref BlockGridComponent g, ref TransformComponent t) =>
        {
            Vector3 local = Vector3.Transform(dir, Quaternion.Inverse(t.Rotation));
            if (!BlockRay.Cast(g.Grid, _blocks, BlockGridSystem.ToGrid(t, origin), local, best, out float d, out Vector3 n, out _)) return;
            best = d;
            bestNormal = Vector3.Transform(n, t.Rotation);
            found = true;
            surface = e;
        });
        if (Ground?.Invoke() is { } ground && ground.Raycast(origin, dir, best, out var below)) (best, bestNormal, found, surface) = (below.Distance, below.Normal, true, Entity.Null);
        if (!found) return false;
        hit = new WorldHit { Distance = best, Normal = bestNormal, Surface = surface };
        return true;
    }
}

