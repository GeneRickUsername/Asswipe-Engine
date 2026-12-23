using Asswipe.Shared.Data.Spills;
using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Ray casts against the <see cref="MapBrushComponent"/> boxes of the loaded map (oriented boxes, analytic) and block grids. The server's
/// world; on the client <c>BepuPhysicsSystem</c> replaces it with its statics, which include the same boxes plus terrain.
/// </summary>
public sealed class MapCollisionQuery : IWorldQuery
{
    private static readonly QueryDescription Brushes = new QueryDescription().WithAll<MapBrushComponent, TransformComponent>();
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

    public bool RaycastWorld(Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit)
    {
        bool found = RaycastUnderPiles(origin, direction, maxDistance, out hit);
        if (_piles == null || _piles.Grids.Count == 0 || maxDistance <= 0f || direction.LengthSquared() < 1e-12f) return found;
        Vector3 dir = Vector3.Normalize(direction);
        foreach (var (grid, solids) in _piles.Grids)
        {
            var (from, along, turn) = (origin, dir, Quaternion.Identity);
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

    public bool RaycastUnderPiles(Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit)
    {
        hit = default;
        if (maxDistance <= 0f || direction.LengthSquared() < 1e-12f) return false;
        Vector3 dir = Vector3.Normalize(direction);
        float best = maxDistance;
        Vector3 bestNormal = Vector3.Zero;
        bool found = false;
        Entity surface = Entity.Null;
        _world.Query(in Brushes, (Entity e, ref MapBrushComponent b, ref TransformComponent t) =>
        {
            if (!b.Collide) return;
            if (MapMath.RayBox(origin, dir, t.Position.ToFloat(), t.Rotation, b.Size * 0.5f, best, out float d, out Vector3 n) && d <= best)
            {
                best = d;
                bestNormal = n;
                found = true;
                surface = e;
            }
        });
        _world.Query(in Grids, (Entity e, ref BlockGridComponent g, ref TransformComponent t) =>
        {
            Vector3 local = Vector3.Transform(dir, Quaternion.Inverse(t.Rotation));
            if (!BlockRay.Cast(g.Grid, _blocks, BlockGridSystem.ToGrid(t, origin), local, best, out float d, out Vector3 n, out _)) return;
            best = d;
            bestNormal = Vector3.Transform(n, t.Rotation);
            found = true;
            surface = e;
        });
        if (!found) return false;
        hit = new WorldHit { Distance = best, Normal = bestNormal, Surface = surface };
        return true;
    }
}

