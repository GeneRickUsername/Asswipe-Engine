using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Editor;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Spawning;

/// <summary>Finds the surface under the mouse, and which way is up there.</summary>
public sealed class SpawnSurfaceSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private SolarBodySystem _bodies = default!;

    private static readonly QueryDescription Planets = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();

    public MapEditorRulesPrototype Rules => Proto.TryIndex<MapEditorRulesPrototype>(MapEditorRulesPrototype.DefaultId) ?? new MapEditorRulesPrototype();

    /// <summary>The surface under the mouse, or, where there is none, a level floor at <paramref name="floor"/>.</summary>
    public bool TryMouse(double floor, out SpawnSpot spot)
    {
        spot = default;
        return EditorViewport.TryMouseRay(out var origin, out var way) && TryAlong(origin, way, floor, out spot);
    }

    /// <summary>What is in the middle of the view.</summary>
    public bool TryAhead(double floor, out SpawnSpot spot)
    {
        spot = default;
        return EditorViewport.TryRay(new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y) * 0.5f, out var origin, out var way) && TryAlong(origin, way, floor, out spot);
    }

    public bool TryAlong(in Vector3D<double> origin, Vector3 way, double floor, out SpawnSpot spot)
    {
        spot = default;
        float reach = Rules.Reach;
        if (Core.WorldQuery.RaycastWorld(origin, way, reach, out var hit))
        {
            var at = origin + way.ToDouble() * hit.Distance;
            spot = new SpawnSpot(at, Upright(at));
            return true;
        }
        // Analytical planet/moon intersection works from Planet and System views too.
        if (_bodies.TryRayBody(origin, way, out _, out _, out _, out var bodyHit, out var bodyUp, landableOnly: true))
        {
            spot = new SpawnSpot(bodyHit, bodyUp);
            return true;
        }
        double far = MathF.Abs(way.Y) > 1e-4f ? (floor - origin.Y) / way.Y : -1.0;
        if (far <= 0.0 || far > reach) return false;
        var flat = origin + way.ToDouble() * far;
        spot = new SpawnSpot(flat, Upright(flat));
        return true;
    }

    /// <summary>The turn that stands something up at a point: away from the planet it is on, else as the map stands.</summary>
    public Quaternion Upright(in Vector3D<double> at)
    {
        var (point, slot, up) = (at, _spaces.SlotAt(at), Vector3.UnitY);
        Core.World.Query(in Planets, (Entity e, ref PlanetComponent planet, ref TransformComponent t) =>
        {
            if (_spaces.SlotOf(e) == slot && (point - t.Position).Length > planet.Radius * 0.5) up = Vector3.Normalize((point - t.Position).ToFloat());
        });
        return QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, up);
    }
}
