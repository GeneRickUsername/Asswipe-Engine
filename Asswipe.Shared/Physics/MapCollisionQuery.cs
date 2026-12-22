using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Ray casts against the <see cref="MapBrushComponent"/> boxes of the loaded map (oriented boxes, analytic). The server's
/// world; on the client <c>BepuPhysicsSystem</c> replaces it with its statics, which include the same boxes plus terrain.
/// </summary>
public sealed class MapCollisionQuery : IWorldQuery
{
    private static readonly QueryDescription Brushes = new QueryDescription().WithAll<MapBrushComponent, TransformComponent>();
    private readonly World _world;

    public MapCollisionQuery(World world) => _world = world;

    public bool RaycastWorld(Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit)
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
        if (!found) return false;
        hit = new WorldHit { Distance = best, Normal = bestNormal, Surface = surface };
        return true;
    }
}

