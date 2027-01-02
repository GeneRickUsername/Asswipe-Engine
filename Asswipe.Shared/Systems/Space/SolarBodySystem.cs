using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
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
    [Dependency] private GroundSystem _ground = default!;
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
            float r = e.Get<PlanetComponent>().Radius;
            _spaces.Map.Hold(_spaces.SlotOf(e), e.Get<TransformComponent>().Position, Reach(r), r - Deepest(e.Get<PlanetComponent>().MaxElevationInMeters));
        });
        KeepTime();
    }

    /// <summary>How far from the middle of a planet everything is part of it (m).</summary>
    private static double Reach(float radius) => Math.Max(radius + Shell, radius * 1.15);

    /// <summary>Deeper under its radius than this there is only rock (m). Its ground goes down about as far as it goes up (<see cref="Asswipe.Shared.Data.Ground.PlanetGround.Lowest"/>).</summary>
    public static double Deepest(float relief) => relief * 1.3 + 200;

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

    /// <summary>Every celestial body in the active solar system (stars, planets, moons — orbitable even without ground).</summary>
    public IEnumerable<string> AllBodies()
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (TrySky(out var system, out _, out _))
        {
            foreach (var b in system.Bodies)
                if (seen.Add(b.Id)) names.Add(b.Id);
        }
        foreach (var b in Landable())
            if (seen.Add(b)) names.Add(b);
        return names;
    }

    /// <summary>
    /// World pose on a celestial body's surface at (<paramref name="latitude"/>, <paramref name="longitude"/>, <paramref name="height"/> over ground)
    /// oriented upright to the planet normal and turned by <paramref name="heading"/> degrees.
    /// </summary>
    public bool TrySurfacePose(string body, double latitude, double longitude, double height, float heading,
        out int slot, out Vector3D<double> at, out Quaternion turn, bool openIfNeeded = false)
    {
        (slot, at, turn) = (0, default, Quaternion.Identity);
        if (string.IsNullOrWhiteSpace(body) || !double.IsFinite(latitude + longitude + height)) return false;
        var planet = PlanetOf(body);
        if (planet == Entity.Null && openIfNeeded && MarkerOf(body) != Entity.Null)
        {
            if (Open(body) >= 0) planet = PlanetOf(body);
        }
        var leans = MapMath.Euler(new Vector3(0f, -heading, 0f));
        var level = SolarSystem.Level(latitude, longitude);
        if (planet != Entity.Null)
        {
            slot = _spaces.SlotOf(planet);
            var ground = _ground.Of(planet.Get<PlanetComponent>());
            var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
            var dir = Vector3D.Transform(Vector3D<double>.UnitY, level);
            double over = ground.Radius + ground.Underfoot(dir) + height;
            at = frame.Out(dir * over);
            turn = Quaternion.Normalize(new SpacePose(default, frame.Turn * level).TurnFloat * leans);
            return true;
        }
        if (!TrySky(out var system, out double time, out _) || system.IndexOf(body) is var idx && idx < 0) return false;
        if (!TryChartFrame(0, system, out int home, out var here)) return false;
        var toHere = Quaternion<double>.Normalize(here.Turn * Quaternion<double>.Conjugate(system.Turned(home, time)));
        var standing = system.Standing(idx, latitude, longitude, time);
        var from = system.Between(home, idx, time) + Vector3D.Transform(Vector3D<double>.UnitY * (system.Bodies[idx].Radius * 1000.0 + height), standing);
        at = here.Middle + Vector3D.Transform(from, toHere);
        turn = Quaternion.Normalize(new SpacePose(default, toHere * standing).TurnFloat * leans);
        return true;
    }

    /// <summary>
    /// Analytical ray-sphere (and terrain-refined when loaded) intersection against celestial bodies in space 0.
    /// Works from any zoom distance (close surface, Planet view, or System view).
    /// </summary>
    public bool TryRayBody(in Vector3D<double> origin, Vector3 ray,
        out string body, out double latitude, out double longitude, out Vector3D<double> hit, out Quaternion upright,
        bool landableOnly = false)
    {
        (body, latitude, longitude, hit, upright) = (string.Empty, 0.0, 0.0, default, Quaternion.Identity);
        if (!TrySky(out var system, out double time, out _)) return false;
        if (!TryChartFrame(0, system, out int home, out var here)) return false;

        HashSet<string>? allowed = landableOnly ? new HashSet<string>(Landable(), StringComparer.Ordinal) : null;
        var dir = Vector3D.Normalize(ray.ToDouble());
        var chart = _rails.Chart(0, 0);
        double bestT = double.PositiveInfinity;
        int bestIdx = -1;
        Vector3D<double> bestCentre = default;
        double bestRadius = 0.0;

        foreach (var (b, centre, _) in chart)
        {
            if (allowed != null && !allowed.Contains(b.Id)) continue;
            int idx = system.IndexOf(b.Id);
            if (idx < 0) continue;
            var planet = PlanetOf(b.Id);
            double r = planet != Entity.Null
                ? planet.Get<PlanetComponent>().Radius + planet.Get<PlanetComponent>().MaxElevationInMeters * 0.35
                : b.Radius * 1000.0;
            if (r < 1.0) continue;
            var oc = origin - centre;
            double bProj = Vector3D.Dot(oc, dir);
            double cVal = oc.LengthSquared - r * r;
            double disc = bProj * bProj - cVal;
            if (disc < 0.0) continue;
            double t = -bProj - Math.Sqrt(disc);
            if (t <= 0.0) continue;
            if (t < bestT) { bestT = t; bestIdx = idx; bestCentre = centre; bestRadius = r; }
        }
        if (bestIdx < 0) return false;

        body = system.Bodies[bestIdx].Id;
        var rawHit = origin + dir * bestT;
        var loaded = PlanetOf(body);
        if (loaded != Entity.Null && _spaces.SlotOf(loaded) == 0)
        {
            var pComp = loaded.Get<PlanetComponent>();
            var frame = GroundSystem.FrameOf(loaded.Get<TransformComponent>());
            var local = frame.In(rawHit);
            var localDir = Vector3D.Normalize(local);
            // Refine onto true terrain surface if ground is ready.
            double rSurf = pComp.Radius;
            if (_ground.Soon(pComp) is { } ground) rSurf = ground.Radius + ground.Underfoot(localDir);
            (latitude, longitude) = SolarSystem.Coordinates(localDir);
            hit = frame.Out(localDir * rSurf);
            var worldUp = Vector3.Normalize(frame.OutWay(localDir).ToFloat());
            upright = QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, worldUp);
            return true;
        }

        // Distant moon or star in system chart coordinates: convert hit into the body's rotating frame.
        var toHere = Quaternion<double>.Normalize(here.Turn * Quaternion<double>.Conjugate(system.Turned(home, time)));
        var bodyRotInMap0 = Quaternion<double>.Normalize(toHere * system.Turned(bestIdx, time));
        var fromCentre = rawHit - bestCentre;
        var localVec = Vector3D.Transform(fromCentre, Quaternion<double>.Conjugate(bodyRotInMap0));
        var unitLocal = Vector3D.Normalize(localVec);
        (latitude, longitude) = SolarSystem.Coordinates(unitLocal);
        hit = bestCentre + Vector3D.Normalize(fromCentre) * (system.Bodies[bestIdx].Radius * 1000.0);
        var up = Vector3.Normalize(fromCentre.ToFloat());
        upright = QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, up);
        return true;
    }

    /// <summary>Returns the centre, rotating frame, radius (m), and max terrain elevation (m) of a body in space 0.</summary>
    public bool TryBodyPoseInSpace0(string body, out Vector3D<double> centre, out Quaternion<double> rotation, out double radiusMeters, out double maxElevMeters)
    {
        (centre, rotation, radiusMeters, maxElevMeters) = (default, Quaternion<double>.Identity, 0.0, 0.0);
        var planet = PlanetOf(body);
        if (planet != Entity.Null && _spaces.SlotOf(planet) == 0)
        {
            var pComp = planet.Get<PlanetComponent>();
            var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
            (centre, rotation, radiusMeters, maxElevMeters) = (frame.Middle, frame.Turn, pComp.Radius, pComp.MaxElevationInMeters);
            return true;
        }
        if (!TrySky(out var system, out double time, out _) || system.IndexOf(body) is var idx && idx < 0) return false;
        if (!TryChartFrame(0, system, out int home, out var here)) return false;
        var toHere = Quaternion<double>.Normalize(here.Turn * Quaternion<double>.Conjugate(system.Turned(home, time)));
        centre = here.Middle + Vector3D.Transform(system.Between(home, idx, time), toHere);
        rotation = Quaternion<double>.Normalize(toHere * system.Turned(idx, time));
        radiusMeters = system.Bodies[idx].Radius * 1000.0;
        if (planet != Entity.Null) maxElevMeters = planet.Get<PlanetComponent>().MaxElevationInMeters;
        return true;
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
        string ground = marker.Get<SolarBodyComponent>().Ground;
        float radius = Proto.TryGetEntityPrototype(ground) is { } bp && Radius(bp) is > 0f and var r ? r : 500f;
        int slot = _spaces.Map.FreeFor(Reach(radius));
        if (slot < 0) { LogWarning($"There is no space left for {body}."); return -1; }
        string mapId = marker.Has<MapEntityComponent>() ? marker.Get<MapEntityComponent>().MapId : string.Empty;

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
