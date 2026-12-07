using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Physics;

/// <summary>Closest static-geometry hit of a world ray.</summary>
public struct WorldHit
{
    public float Distance;
    public Vector3 Normal;
}

/// <summary>
/// Ray against characters (not level geometry): distance to the nearest character along the ray, skipping
/// <paramref name="ignore"/>. The client answers with DamageSystem's bone colliders, the server with FirearmSystem's capsules.
/// </summary>
public delegate bool CharacterRaycast(Vector3 origin, Vector3 direction, float maxDistance, Entity ignore, out float distance);

/// <summary>
/// Ray queries against static level geometry, shared by character movement, the aim rig and weapons so the same code runs
/// on the client (Bepu statics: terrain chunks, map boxes) and on the dedicated server (no Bepu: map boxes analytically).
/// <see cref="Core.WorldQuery"/> holds the active provider.
/// </summary>
public interface IWorldQuery
{
    bool RaycastWorld(Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit);
}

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
        _world.Query(in Brushes, (ref MapBrushComponent b, ref TransformComponent t) =>
        {
            if (!b.Collide) return;
            if (MapMath.RayBox(origin, dir, t.Position.ToFloat(), t.Rotation, b.Size * 0.5f, best, out float d, out Vector3 n) && d <= best)
            {
                best = d;
                bestNormal = n;
                found = true;
            }
        });
        if (!found) return false;
        hit = new WorldHit { Distance = best, Normal = bestNormal };
        return true;
    }
}
