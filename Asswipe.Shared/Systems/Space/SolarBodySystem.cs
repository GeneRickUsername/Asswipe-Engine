using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Maps;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Knows which planets of the map are which bodies of its solar system, and gives a moon a space of its own, with its ground in
/// the middle, once someone needs it.
/// </summary>
public sealed class SolarBodySystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SolarSystemSystem _solar = default!;
    [Dependency] private RailsSystem _rails = default!;
    [Dependency] private MapSystem _maps = default!;

    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<SolarBodyComponent>();

    /// <summary>How far out from its middle someone belongs to a moon, in radii.</summary>
    private const float Hull = 1.5f;
    /// <summary>How far (m) over its ground everything is part of a planet, whatever other spaces are open.</summary>
    private const double Shell = 1000;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -199; // right after the spaces are known

    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev) => _spaces.Map.LetGo();

    public override void Update(float deltaTime)
    {
        Core.World.Query(in Bodies, (Entity e, ref SolarBodyComponent _) =>
        {
            if (!e.Has<PlanetComponent>()) return;
            _spaces.Map.Hold(_spaces.SlotOf(e), e.Get<TransformComponent>().Position, e.Get<PlanetComponent>().Radius + Shell);
        });
        KeepTime();
    }

    /// <summary>The sky over a moon goes at the pace of the map's.</summary>
    private void KeepTime()
    {
        if (_solar.PlaceOf(0) is var map && map == Entity.Null) return;
        var from = map.Get<SkyPlaceComponent>();
        foreach (int slot in _spaces.Map.Open)
        {
            if (slot == 0 || _solar.PlaceOf(slot) is var place && (place == Entity.Null || !place.Has<RailsComponent>())) continue;
            ref var sky = ref place.Get<SkyPlaceComponent>();
            (sky.Hours, sky.Speed, sky.Orbits) = (from.Hours, from.Speed, from.Orbits);
        }
    }

    /// <summary>The solar system the map lies in, the time in it (s), and how fast that goes.</summary>
    public bool TrySky(out SolarSystem system, out double time, out double speed)
    {
        (system, time, speed) = (null!, 0.0, 1.0);
        var place = _solar.PlaceOf(0);
        if (place == Entity.Null) return false;
        var sky = place.Get<SkyPlaceComponent>();
        if (_solar.Find(sky) is not { } found) return false;
        (system, time, speed) = (found, _solar.TimeOf(sky), sky.Speed);
        return true;
    }

    /// <summary>Frame shared by orbit lines, picking and the editor sky, even on maps without terrain.</summary>
    public bool TryChartFrame(int slot, SolarSystem system, out int home, out PlanetFrame frame)
    {
        if (TryPlanet(slot, out string name, out frame)) return (home = system.IndexOf(name)) >= 0;
        home = -1;
        var entity = _solar.PlaceOf(slot);
        if (entity == Entity.Null) return false;
        var sky = entity.Get<SkyPlaceComponent>();
        home = system.IndexOf(sky.Body);
        if (home < 0) return false;
        var q = Quaternion<double>.Conjugate(SolarSystem.Level(sky.Latitude, sky.Longitude));
        frame = new PlanetFrame(_spaces.Map.Middle(slot) - Vector3D<double>.UnitY * (system.Bodies[home].Radius * 1000 + sky.Height),
            new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W));
        return true;
    }

    /// <summary>The named planet that lies in a space.</summary>
    public bool TryPlanet(int slot, out string body, out PlanetFrame frame)
    {
        var (name, lies) = (string.Empty, default(PlanetFrame));
        Core.World.Query(in Bodies, (Entity e, ref SolarBodyComponent b) =>
        {
            if (!e.Has<PlanetComponent>() || _spaces.SlotOf(e) != slot) return;
            (name, lies) = (b.Body, GroundSystem.FrameOf(e.Get<TransformComponent>()));
        });
        (body, frame) = (name, lies);
        return body.Length > 0;
    }

    /// <summary>The planet entity of a body, once its ground is there.</summary>
    public Entity PlanetOf(string body)
    {
        var found = Entity.Null;
        Core.World.Query(in Bodies, (Entity e, ref SolarBodyComponent b) => { if (b.Body == body && e.Has<PlanetComponent>()) found = e; });
        return found;
    }

    /// <summary>Whether an orbit never gets as low as the highest ground of what it goes round.</summary>
    public bool Clears(in RailsComponent row)
    {
        if (!TrySky(out var system, out _, out _) || system.IndexOf(row.Body) is var i && i < 0) return false;
        double top = system.Bodies[i].Radius * 1000.0;
        if (PlanetOf(row.Body) is var planet && planet != Entity.Null) top = planet.Get<PlanetComponent>().Radius + planet.Get<PlanetComponent>().MaxElevationInMeters;
        return row.Orbit.Range.Low > top;
    }

    /// <summary>The body whose ground a point is over, and where over it: degrees, and metres over its radius.</summary>
    public bool TryCoordinates(in Vector3D<double> point, out string body, out double latitude, out double longitude, out double height)
    {
        (latitude, longitude, height) = (0.0, 0.0, 0.0);
        if (!TryPlanet(_spaces.SlotAt(point), out body, out var frame)) return false;
        var from = frame.In(point);
        double far = from.Length;
        if (far < 1.0) return false;
        (latitude, longitude) = SolarSystem.Coordinates(from / far);
        height = far - PlanetOf(body).Get<PlanetComponent>().Radius;
        return true;
    }

    /// <summary>What stands for a moon whose ground isn't there yet.</summary>
    public Entity MarkerOf(string body)
    {
        var found = Entity.Null;
        Core.World.Query(in Bodies, (Entity e, ref SolarBodyComponent b) => { if (b.Body == body && !e.Has<PlanetComponent>() && b.Ground.Length > 0) found = e; });
        return found;
    }

    /// <summary>The bodies a level can be locked to.</summary>
    public IEnumerable<string> Landable()
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        Core.World.Query(in Bodies, (ref SolarBodyComponent b) => names.Add(b.Body));
        return names;
    }

    /// <summary>Where the middle of a body is in the map's own space.</summary>
    public bool TryMiddle(string body, out Vector3D<double> middle)
    {
        middle = default;
        if (_rails.MotionOf(new RailsComponent { Body = body }, 0, Vector3.Zero) is not { } motion) return false;
        middle = motion.Position;
        return true;
    }

    /// <summary>The space a body's ground lies in, opened if it has to be. -1 when it has no ground.</summary>
    public int Open(string body)
    {
        if (PlanetOf(body) is var there && there != Entity.Null) return _spaces.SlotOf(there);
        var marker = MarkerOf(body);
        if (marker == Entity.Null || !TrySky(out var system, out _, out _) || system.IndexOf(body) < 0) return -1;
        _spaces.Look();
        int slot = _spaces.Map.Free();
        if (slot < 0) { LogWarning($"There is no space left for {body}."); return -1; }
        string ground = marker.Get<SolarBodyComponent>().Ground, mapId = marker.Has<MapEntityComponent>() ? marker.Get<MapEntityComponent>().MapId : string.Empty;

        var level = new MapDocument();
        level.Add(ground);
        _spaces.Map.Add(slot);
        var spawned = _maps.Instantiate(level, mapId, mapInit: false, _spaces.Map.Middle(slot), slot, space =>
        {
            ref var info = ref space.Get<MapInfoComponent>();
            (info.Name, info.AirPressure, info.KillHeight) = (body, 0f, 0f);
            // Its own axes, so that the sky over it is right: they are those of a map on its north pole.
            var sky = _solar.PlaceOf(0).Get<SkyPlaceComponent>();
            (sky.Body, sky.Latitude, sky.Longitude, sky.Height) = (body, 90.0, -90.0, 0.0);
            AddComponent(space, sky);
            float radius = Proto.TryGetEntityPrototype(ground) is { } bp && Radius(bp) is > 0f and var r ? r : 500f;
            AddComponent(space, new ShipComponent { Around = 0, HullSize = new Vector3(radius * 2f * Hull) });
            AddComponent(space, new RailsComponent { Body = body });
        });
        var planet = spawned.FirstOrDefault(e => e.Has<PlanetComponent>(), Entity.Null);
        if (planet == Entity.Null) LogWarning($"'{ground}' is no planet, so {body} has no ground.");
        else if (planet.Has<SolarBodyComponent>()) planet.Get<SolarBodyComponent>().Body = body;
        else AddComponent(planet, new SolarBodyComponent { Body = body });
        Look();
        LogInfo($"{body} is space {slot}.");
        return planet == Entity.Null ? -1 : slot;
    }

    private float Radius(Asswipe.Shared.Prototypes.EntityPrototype prototype) =>
        Proto.Get<PlanetComponent>(new MapEntity { Proto = prototype.ID }).Radius;

    /// <summary>Works out again where all the spaces are, after one opened.</summary>
    public void Look()
    {
        _spaces.Look();
        Update(0f);
        _rails.Look();
        _ships.Look();
    }
}
