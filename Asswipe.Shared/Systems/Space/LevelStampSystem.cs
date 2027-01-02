using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Space;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Maps;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Stamps levels into the world (<see cref="LevelStampComponent"/>). One that stands still becomes part of the space it is in, and
/// one that moves gets a space of its own that goes round on a formula. A stamp is only a row until someone comes near; then its
/// level is loaded, and it stays. Whoever decides runs this: the server, or a client that plays alone or edits.
/// </summary>
public sealed class LevelStampSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SolarBodySystem _bodies = default!;
    [Dependency] private RailsSystem _rails = default!;
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private MapSystem _maps = default!;

    private static readonly QueryDescription Stamps = new QueryDescription().WithAll<LevelStampComponent, LevelStampStateComponent>();
    private static readonly QueryDescription People = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private static readonly QueryDescription Ghosts = new QueryDescription().WithAll<TransformComponent>().WithAny<GhostComponent, GhostBodyComponent>();
    private static readonly QueryDescription Brought = new QueryDescription().WithAll<MapEntityComponent>();

    /// <summary>Seconds between two looks at who is near.</summary>
    private const float Every = 0.5f;
    /// <summary>How many points along each side of a level look for the highest ground under it.</summary>
    private const int Probes = 7;

    private readonly Dictionary<string, (DateTime Written, MapDocument Level, ShipHull Hull)> _levels = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The levels a stamp is in, outermost first, by its number. Its own is the last.</summary>
    private readonly Dictionary<int, string[]> _chains = new();
    private readonly Dictionary<int, (PlanetGround Ground, int OwnerId)> _gradedStamps = new();
    private int _last;
    private float _waited;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -190; // once it is known where everything is

    private SpaceRulesPrototype Rules => Proto.TryIndex<SpaceRulesPrototype>(SpaceRulesPrototype.DefaultId) ?? new SpaceRulesPrototype();

    [Event]
    public void OnMapInit(Entity<LevelStampComponent> ent, ref MapInitEvent ev) => Begin(ent.Owner, mapInit: true);

    /// <summary>Makes a stamp the game's business. In the editor nothing in it comes to life.</summary>
    public void Begin(Entity stamp, bool mapInit)
    {
        if (stamp.Has<LevelStampStateComponent>()) return;
        _bodies.TrySky(out _, out double time, out _);
        int id = ++_last;
        AddComponent(stamp, new LevelStampStateComponent { Id = id, Since = time, MapInit = mapInit });
        var outer = _chains.GetValueOrDefault(MapSystem.StampOf(stamp), [_maps.CurrentMapId]);
        _chains[id] = [.. outer, stamp.Get<LevelStampComponent>().Level];
    }

    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev)
    {
        foreach (var (_, graded) in _gradedStamps)
            graded.Ground.ClearGradePads(graded.OwnerId);
        _gradedStamps.Clear();
        _chains.Clear();
    }

    public override void Update(float deltaTime)
    {
        if ((_waited += deltaTime) < Every) return;
        _waited = 0f;
        var asleep = new List<Entity>();
        Core.World.Query(in Stamps, (Entity e, ref LevelStampStateComponent state) => { if (state is { Loaded: false, Refused: false }) asleep.Add(e); });
        if (asleep.Count == 0) return;
        var near = Near();
        foreach (var stamp in asleep)
            if (stamp.IsAlive() && Close(stamp, near)) Load(stamp, out _);
    }

    private List<Vector3D<double>> Near()
    {
        var near = new List<Vector3D<double>>();
        Core.World.Query(in People, (ref CombatMovementComponent move, ref TransformComponent t) => { if (move.PlayerControlled) near.Add(t.Position); });
        Core.World.Query(in Ghosts, (ref TransformComponent t) => near.Add(t.Position));
        return near;
    }

    private bool Close(Entity stamp, List<Vector3D<double>> people)
    {
        var what = stamp.Get<LevelStampComponent>();
        var rules = Rules;
        // The ground of a moon has to be there first.
        if (what.On.Length > 0 && _bodies.PlanetOf(what.On) == Entity.Null && _bodies.MarkerOf(what.On) != Entity.Null)
        {
            if (!_bodies.TryMiddle(what.On, out var moon)) return false;
            return people.Any(p => _ships.Between(_spaces.SlotAt(p), 0, out var out_) && (out_.Of(p) - moon).Length < rules.MoonWake) && _bodies.Open(what.On) >= 0 && Close(stamp, people);
        }
        if (!TryPlace(stamp, out int slot, out var at, out _, out var hull, out string error)) { Refuse(stamp, error); return false; }
        double reach = rules.StampWake + hull.Center.Length() + hull.Half.Length();
        return people.Any(p => _ships.Between(_spaces.SlotAt(p), slot, out var pose) && (pose.Of(p) - at).Length < reach);
    }

    private void Refuse(Entity stamp, string why)
    {
        stamp.Get<LevelStampStateComponent>().Refused = true;
        LogWarning($"The stamp of '{stamp.Get<LevelStampComponent>().Level}' can't be placed: {why}");
    }

    // ------------------------------------------------------------------ where

    /// <summary>A level and the box round it, read again when its file changed.</summary>
    public bool TryLevel(string id, out MapDocument level, out ShipHull hull, out string error)
    {
        (level, hull, error) = (null!, default, string.Empty);
        if (MapFiles.Resolve(id) is not { } path) { error = $"There is no level '{id}'."; return false; }
        var written = File.GetLastWriteTimeUtc(path);
        if (!_levels.TryGetValue(id, out var known) || known.Written != written)
        {
            if (!MapSerializer.TryLoad(path, out var read, out error)) return false;
            _levels[id] = known = (written, read, LevelStamping.Bounds(Proto, read));
        }
        (level, hull) = (known.Level, known.Hull);
        return true;
    }

    /// <summary>Where a stamp is now: the space round it, and its level's origin and turn there.</summary>
    public bool TryPlace(Entity stamp, out int slot, out Vector3D<double> at, out Quaternion turn, out ShipHull hull, out string error)
    {
        var what = stamp.Get<LevelStampComponent>();
        (slot, at, turn) = (0, default, Quaternion.Identity);
        if (!TryLevel(what.Level, out _, out hull, out error) || !TryStart(what, Stands(stamp), hull, out slot, out at, out turn, out error)) return false;
        if (!what.Moves || TryRails(what, slot, at, turn, stamp.Get<LevelStampStateComponent>().Since, out var rails, out error) is false) return error.Length == 0;
        if (rails is { } railed && _rails.MotionOf(railed, slot, Vector3.Zero) is { } motion)
            (at, turn) = (_spaces.Map.Middle(slot) + motion.Position, new SpacePose(default, motion.Rotation).TurnFloat);
        return true;
    }

    private static TransformComponent? Stands(Entity stamp) => stamp.Has<TransformComponent>() ? stamp.Get<TransformComponent>() : null;

    /// <summary>Where a stamp that isn't made yet would begin.</summary>
    /// <param name="path">The way it goes from there, as it lies in that space now. Empty when it is locked or only drifts.</param>
    public bool TryPreview(in LevelStampComponent what, in TransformComponent stands, int points, List<Vector3D<double>> path, out int slot, out Vector3D<double> at, out Quaternion turn, out ShipHull hull, out string error)
    {
        path.Clear();
        (slot, at, turn) = (0, default, Quaternion.Identity);
        if (!TryLevel(what.Level, out _, out hull, out error) || !TryStart(what, stands, hull, out slot, out at, out turn, out error)) return false;
        if (!what.Moves) return true;
        _bodies.TrySky(out _, out double now, out _);
        if (!TryRails(what, slot, at, turn, now, out var rails, out error)) return false;
        if (rails is { } goes) _rails.Trace(goes, slot, points, path);
        return true;
    }

    /// <summary>Where a stamp begins. Something counted from a star has no ground, and lies in the map's own space.</summary>
    private bool TryStart(in LevelStampComponent what, TransformComponent? stands, in ShipHull hull, out int slot, out Vector3D<double> at, out Quaternion turn, out string error)
    {
        (slot, at, turn, error) = (0, default, Quaternion.Identity, string.Empty);
        var leans = MapMath.Euler(new Vector3(-what.Pitch, -what.Heading, what.Roll));
        if (what.On.Length == 0)
        {
            if (stands is not { } t) { error = "It says neither a body nor a place."; return false; }
            (slot, at, turn) = (_spaces.SlotAt(t.Position), t.Position, Quaternion.Normalize(t.Rotation * leans));
            return true;
        }
        if (!double.IsFinite(what.Latitude + what.Longitude + what.Height)) { error = "Its place is no number."; return false; }
        if (_bodies.PlanetOf(what.On) is var planet && planet != Entity.Null)
        {
            slot = _spaces.SlotOf(planet);
            var ground = _ground.Of(planet.Get<PlanetComponent>());
            var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
            var level = SolarSystem.Level(what.Latitude, what.Longitude);
            double over = ground.Radius + what.Height;
            if (!what.Moves) over = GradeBase(ground, level, leans, hull) + what.Height - hull.Center.Y + hull.Half.Y;
            at = frame.Out(Vector3D.Transform(Vector3D<double>.UnitY * over, level));
            turn = Quaternion.Normalize(new SpacePose(default, frame.Turn * level).TurnFloat * leans);
            return true;
        }
        if (!what.Moves) { error = $"'{what.On}' has no ground to lock it to. Give it a velocity to go round it."; return false; }
        if (!_bodies.TrySky(out var system, out double time, out _) || system.IndexOf(what.On) is var body && body < 0) { error = $"The map has no body called '{what.On}'."; return false; }
        if (!_bodies.TryPlanet(0, out string home, out var here)) { error = "The map has no planet to count from."; return false; }
        var toHere = Quaternion<double>.Normalize(here.Turn * Quaternion<double>.Conjugate(system.Turned(system.IndexOf(home), time)));
        var standing = system.Standing(body, what.Latitude, what.Longitude, time);
        var from = system.Between(system.IndexOf(home), body, time) + Vector3D.Transform(Vector3D<double>.UnitY * (system.Bodies[body].Radius * 1000.0 + what.Height), standing);
        at = here.Middle + Vector3D.Transform(from, toHere);
        turn = Quaternion.Normalize(new SpacePose(default, toHere * standing).TurnFloat * leans);
        return true;
    }

    /// <summary>
    /// Balanced cut-and-fill base elevation (55th percentile of unmodified <see cref="PlanetGround.RawHeightOf"/> under the
    /// stamp footprint) so static surface stamps embed cleanly into hillsides with uphill cuts and downhill fills instead of
    /// floating on stilts above the highest corner.
    /// </summary>
    private static double GradeBase(PlanetGround ground, Quaternion<double> level, Quaternion leans, in ShipHull hull)
    {
        var up = Vector3D.Transform(Vector3D<double>.UnitY, level);
        Span<double> samples = stackalloc double[Probes * Probes];
        int n = 0;
        for (int i = 0; i < Probes; i++)
        for (int j = 0; j < Probes; j++)
        {
            var side = hull.Center + new Vector3(hull.Half.X * (2f * i / (Probes - 1) - 1f), 0f, hull.Half.Z * (2f * j / (Probes - 1) - 1f));
            side.Y = 0f;
            var out_ = up * ground.Radius + Vector3D.Transform(Vector3.Transform(side, leans).ToDouble(), level);
            var way = Vector3D.Normalize(out_);
            samples[n++] = Vector3D.Dot(way * (ground.Radius + ground.RawHeightOf(way)), up);
        }
        samples[..n].Sort();
        return samples[(int)((n - 1) * 0.55)];
    }

    /// <summary>The path of a satellite. Null rails, and true, where nothing pulls: it only drifts.</summary>
    private bool TryRails(in LevelStampComponent what, int slot, in Vector3D<double> at, Quaternion turn, double since, out RailsComponent? rails, out string error)
    {
        (rails, error) = (null, string.Empty);
        if (!_bodies.TrySky(out var system, out _, out _) || !_bodies.TryPlanet(slot, out string home, out var frame)) return true;
        int from = system.IndexOf(home);
        int body = what.On.Length > 0 ? system.IndexOf(what.On) : from;
        if (from < 0 || body < 0) return true;
        double mu = system.Bodies[body].Mu * 1e9;
        Quaternion<double> toSystem;
        Vector3D<double> place;
        Vector3D<double> speed;
        if (body == from)
        {
            // Its place in the turning axes of the planet is the one it had when it began.
            toSystem = Quaternion<double>.Normalize(system.Turned(body, since) * Quaternion<double>.Conjugate(frame.Turn));
            place = Vector3D.Transform(at - frame.Middle, toSystem);
        }
        else
        {
            var standing = system.Standing(body, what.Latitude, what.Longitude, since);
            place = Vector3D.Transform(Vector3D<double>.UnitY * (system.Bodies[body].Radius * 1000.0 + what.Height), standing);
            var wasHere = Quaternion<double>.Normalize(frame.Turn * Quaternion<double>.Conjugate(system.Turned(from, since)));
            toSystem = Quaternion<double>.Conjugate(wasHere);
        }
        // East, up and north where it begins.
        var up = Vector3D.Normalize(place);
        var north = Vector3D.Transform(Vector3D<double>.UnitY, system.Turned(body, since));
        var east = Vector3D.Cross(north, up);
        east = east.Length < 1e-9 ? Vector3D.Normalize(Vector3D.Cross(up, Vector3D<double>.UnitX)) : Vector3D.Normalize(east);
        speed = east * what.Velocity.X + up * what.Velocity.Y + Vector3D.Cross(up, east) * what.Velocity.Z;
        var path = new Orbit(place, speed, mu, since);
        double ground = system.Bodies[body].Radius * 1000.0;
        if (_bodies.PlanetOf(system.Bodies[body].Id) is var planet && planet != Entity.Null) ground += _ground.Of(planet.Get<PlanetComponent>()).Highest;
        if (path.Range.Low < ground) { error = $"That path hits {system.Bodies[body].Id}: its lowest point is {(path.Range.Low - ground):0} m over the highest ground."; return false; }
        var own = body == from ? Quaternion<double>.Normalize(toSystem * Wide(turn)) : Quaternion<double>.Normalize(system.Standing(body, what.Latitude, what.Longitude, since) * Wide(MapMath.Euler(new Vector3(-what.Pitch, -what.Heading, what.Roll))));
        rails = new RailsComponent { Body = system.Bodies[body].Id, Position = place, Velocity = speed, Mu = mu, Since = since, Turn = own };
        return true;
    }

    private static Quaternion<double> Wide(Quaternion q) => new(q.X, q.Y, q.Z, q.W);

    /// <summary>The speed (m/s) that keeps something in a round orbit at a height over a body. 0 when the map has no such body.</summary>
    public double RoundSpeed(string body, double height)
    {
        if (!_bodies.TrySky(out var system, out _, out _) || system.IndexOf(body) is var i && i < 0) return 0.0;
        var b = system.Bodies[i];
        double from = b.Radius * 1000.0 + height;
        return from > 0.0 ? Math.Sqrt(b.Mu * 1e9 / from) : 0.0;
    }

    /// <summary>The path a stamp would take: its lowest and highest height over the body's radius, and how long it takes (s).</summary>
    public bool TryPath(in LevelStampComponent what, out double low, out double high, out double period)
    {
        (low, high, period) = (0.0, 0.0, 0.0);
        if (!what.Moves || !_bodies.TrySky(out var system, out _, out _) || system.IndexOf(what.On) is var i && i < 0) return false;
        double radius = system.Bodies[i].Radius * 1000.0;
        var v = what.Velocity;
        var path = new Orbit(new Vector3D<double>(0.0, radius + what.Height, 0.0), new Vector3D<double>(v.X, v.Y, -v.Z), system.Bodies[i].Mu * 1e9, 0.0);
        (low, high, period) = (path.Range.Low - radius, path.Range.High - radius, path.Period);
        return true;
    }

    /// <summary>
    /// Detailed orbital preview for editors: computes the path points, periapsis/apoapsis positions in space <paramref name="slot"/>,
    /// prograde velocity direction, inclination, eccentricity, and whether the orbit clears terrain — even when it impacts the body!
    /// </summary>
    public bool TryOrbitDetails(in LevelStampComponent what, in TransformComponent stands, int points, List<Vector3D<double>> path,
        out int slot, out Vector3D<double> at, out Quaternion turn, out ShipHull hull,
        out double lowOverRadius, out double highOverRadius, out double maxTerrainElev, out double period,
        out double eccentricity, out double inclinationDeg,
        out Vector3D<double> periPos, out Vector3D<double> apoPos, out Vector3D<double> velWorld, out bool crashes)
    {
        path.Clear();
        (slot, at, turn, hull) = (0, default, Quaternion.Identity, default);
        (lowOverRadius, highOverRadius, maxTerrainElev, period, eccentricity, inclinationDeg) = (0, 0, 0, 0, 0, 0);
        (periPos, apoPos, velWorld, crashes) = (default, default, default, false);

        if (!TryLevel(what.Level, out _, out hull, out _)) return false;
        if (!TryStart(what, stands, hull, out slot, out at, out turn, out _)) return false;
        if (!what.Moves || !_bodies.TrySky(out var system, out double now, out _) || !_bodies.TryPlanet(slot, out string home, out var frame)) return false;

        int from = system.IndexOf(home);
        int body = what.On.Length > 0 ? system.IndexOf(what.On) : from;
        if (from < 0 || body < 0) return false;

        double mu = system.Bodies[body].Mu * 1e9;
        double radius = system.Bodies[body].Radius * 1000.0;
        if (_bodies.PlanetOf(system.Bodies[body].Id) is var planet && planet != Entity.Null)
            maxTerrainElev = _ground.Of(planet.Get<PlanetComponent>()).Highest;

        Quaternion<double> toSystem;
        Vector3D<double> place;
        if (body == from)
        {
            toSystem = Quaternion<double>.Normalize(system.Turned(body, now) * Quaternion<double>.Conjugate(frame.Turn));
            place = Vector3D.Transform(at - frame.Middle, toSystem);
        }
        else
        {
            var standing = system.Standing(body, what.Latitude, what.Longitude, now);
            place = Vector3D.Transform(Vector3D<double>.UnitY * (radius + what.Height), standing);
            var wasHere = Quaternion<double>.Normalize(frame.Turn * Quaternion<double>.Conjugate(system.Turned(from, now)));
            toSystem = Quaternion<double>.Conjugate(wasHere);
        }

        var up = Vector3D.Normalize(place);
        var north = Vector3D.Transform(Vector3D<double>.UnitY, system.Turned(body, now));
        var east = Vector3D.Cross(north, up);
        east = east.Length < 1e-9 ? Vector3D.Normalize(Vector3D.Cross(up, Vector3D<double>.UnitX)) : Vector3D.Normalize(east);
        var localNorth = Vector3D.Cross(up, east);
        var speed = east * what.Velocity.X + up * what.Velocity.Y + localNorth * what.Velocity.Z;

        var orb = new Orbit(place, speed, mu, now);
        var (low, high) = orb.Range;
        lowOverRadius = low - radius;
        highOverRadius = double.IsFinite(high) ? high - radius : double.PositiveInfinity;
        period = orb.Period;
        crashes = low < radius + maxTerrainElev;

        double rLen = place.Length;
        var eVec = (place * (speed.LengthSquared / mu - 1.0 / rLen)) - speed * (Vector3D.Dot(place, speed) / mu);
        eccentricity = eVec.Length;
        var hVec = Vector3D.Cross(place, speed);
        inclinationDeg = hVec.Length > 1e-9
            ? Math.Acos(Math.Clamp(Vector3D.Dot(Vector3D.Normalize(hVec), Vector3D.Normalize(north)), -1.0, 1.0)) * (180.0 / Math.PI)
            : 0.0;

        var rails = new RailsComponent { Body = system.Bodies[body].Id, Position = place, Velocity = speed, Mu = mu, Since = now, Turn = Quaternion<double>.Identity };
        if (points > 0) _rails.Trace(rails, slot, points, path);

        // Convert periapsis, apoapsis, and velocity back into space `slot`.
        var fromSystem = Quaternion<double>.Conjugate(toSystem);
        var bodyMiddle = body == from
            ? frame.Middle
            : frame.Middle + Vector3D.Transform(system.Between(from, body, now), fromSystem);
        var periDir = eccentricity > 1e-5 ? Vector3D.Normalize(eVec) : Vector3D.Normalize(place);
        periPos = bodyMiddle + Vector3D.Transform(periDir * low, fromSystem);
        apoPos = double.IsFinite(high) ? bodyMiddle + Vector3D.Transform(-periDir * high, fromSystem) : default;
        velWorld = Vector3D.Transform(speed, fromSystem);
        return true;
    }

    // ------------------------------------------------------------------ stamping

    /// <summary>Whether a stamp can go where it says, in the map as it is.</summary>
    public bool Check(in LevelStampComponent what, out string error)
    {
        if (!TryLevel(what.Level, out var level, out _, out error)) return false;
        if (string.Equals(what.Level, _maps.CurrentMapId, StringComparison.OrdinalIgnoreCase)) { error = "A level can't be stamped into itself."; return false; }
        var parentChain = string.IsNullOrEmpty(_maps.CurrentMapId) ? Array.Empty<string>() : new[] { _maps.CurrentMapId };
        if (parentChain.Length > 0 && !MapDependencyGuard.ValidateEmbed(parentChain, what.Level, level, Proto, out error)) return false;
        return true;
    }

    /// <summary>Makes a new stamp while the game runs. It lasts until the map is loaded again.</summary>
    public Entity Make(in LevelStampComponent what, in TransformComponent at, bool mapInit, out string error)
    {
        if (!_maps.IsLoaded) { error = "No map is loaded."; return Entity.Null; }
        if (!Check(what, out error)) return Entity.Null;
        var stamp = Proto.SpawnFromPrototype("LevelStamp");
        if (stamp == Entity.Null) { error = "The LevelStamp prototype is missing."; return Entity.Null; }
        stamp.Get<LevelStampComponent>() = what;
        stamp.Get<TransformComponent>() = at;
        AddComponent(stamp, new MapEntityComponent { MapId = _maps.CurrentMapId });
        Begin(stamp, mapInit);
        if (!Load(stamp, out error)) { DespawnEntity(stamp); return Entity.Null; }
        _maps.EntitySpawned?.Invoke(stamp);
        return stamp;
    }

    /// <summary>Makes a stamp, and once that worked takes the one it replaces away. <see cref="Entity.Null"/> replaces nothing.</summary>
    public bool Replace(Entity old, in LevelStampComponent what, in TransformComponent at, bool mapInit, out string error)
    {
        if (old != Entity.Null && Occupied(old)) { error = "A player is in it."; return false; }
        if (Make(what, at, mapInit, out error) == Entity.Null) return false;
        return old == Entity.Null || Remove(old, out error);
    }

    /// <summary>Brings the level of a stamp into the world now.</summary>
    public bool Load(Entity stamp, out string error)
    {
        error = string.Empty;
        if (!stamp.Has<LevelStampStateComponent>()) { error = "It isn't running here."; return false; }
        var state = stamp.Get<LevelStampStateComponent>();
        if (state.Loaded) return true;
        var what = stamp.Get<LevelStampComponent>();
        bool Fail(string why, out string error) { error = why; Refuse(stamp, why); return false; }

        var chain = _chains.GetValueOrDefault(state.Id, []);
        var ancestors = chain.Length > 0 ? chain[..^1] : Array.Empty<string>();
        if (ancestors.Contains(what.Level, StringComparer.OrdinalIgnoreCase)) return Fail("A level can't contain itself.", out error);
        if (ancestors.Length > MapDependencyGuard.MaxDepth) return Fail($"Map dependency chains beyond depth {MapDependencyGuard.MaxDepth} are blocked.", out error);
        if (what.On.Length > 0) _bodies.Open(what.On);
        if (!TryLevel(what.Level, out var level, out var hull, out error)) return Fail(error, out error);
        if (!MapDependencyGuard.ValidateEmbed(ancestors, what.Level, level, Proto, out error)) return Fail(error, out error);
        if (!TryStart(what, Stands(stamp), hull, out int slot, out var at, out var turn, out error)) return Fail(error, out error);

        // A ship flies and a ring spins, so they need a space of their own even when they begin at rest.
        bool ship = level.Settings is { } settings && (Proto.Has<ShipComponent>(settings) || Proto.Has<SpinComponent>(settings));
        if (!what.Moves && !ship)
        {
            GradeSurfaceForStamp(state.Id, what, at, turn, hull);
            stamp.Get<LevelStampStateComponent>() = state with { Loaded = true, Slot = slot, At = at, Turn = turn, Hull = hull };
            Pin(stamp, at, turn);
            Begun(_maps.Stamp(level, what.Level, state.MapInit, new StampPlace(at, turn, state.Id), slot, own: false), state.MapInit);
            LogInfo($"Stamped '{what.Level}' into space {slot}.");
            return true;
        }

        RailsComponent? rails = null;
        if (what.Moves && !TryRails(what, slot, at, turn, state.Since, out rails, out error)) return Fail(error, out error);
        _spaces.Look();
        int made = _spaces.Map.Free();
        if (made < 0) return Fail($"All {SpaceMap.Most} spaces are taken.", out error);
        _spaces.Map.Add(made);
        var middle = _spaces.Map.Middle(made);
        stamp.Get<LevelStampStateComponent>() = state with { Loaded = true, Slot = made, At = middle, Turn = Quaternion.Identity, Hull = hull };
        Pin(stamp, at, turn);
        var from = at - _spaces.Map.Middle(slot);
        var spawned = _maps.Stamp(level, what.Level, state.MapInit, new StampPlace(middle, Quaternion.Identity, state.Id), made, own: true, space =>
        {
            // The world has its own sky, and nothing stops a fall.
            if (space.Has<SkyPlaceComponent>()) RemoveComponent<SkyPlaceComponent>(space);
            ref var info = ref space.Get<MapInfoComponent>();
            (info.AirPressure, info.KillHeight) = (0f, 0f);
            var own = space.Has<ShipComponent>() ? space.Get<ShipComponent>() : new ShipComponent { HullCenter = hull.Center, HullSize = (hull.Half + new Vector3(Rules.StampMargin)) * 2f };
            own.Around = slot;
            // Without a planet its velocity is along its own axes.
            var drift = rails == null && what.Moves ? Vector3.Transform(new Vector3(what.Velocity.X, what.Velocity.Y, -what.Velocity.Z), turn).ToDouble() : default;
            own.Motion = new ShipMotion(from, Wide(turn), drift, RailsSystem.SpinOf(space), Vector3.Zero);
            own.Since = Core.NetworkMessageManager.Clock.Now.TotalSeconds;
            if (space.Has<ShipComponent>()) space.Get<ShipComponent>() = own; else AddComponent(space, own);
            if (rails is { } path) AddComponent(space, path);
            if (!state.MapInit) AddComponent(space, new MooredComponent());
        });
        _bodies.Look();
        Begun(spawned, state.MapInit);
        LogInfo($"Stamped '{what.Level}' as space {made}, {(rails == null ? "drifting" : $"around {rails.Value.Body}")}.");
        return true;
    }

    private void GradeSurfaceForStamp(int stampId, in LevelStampComponent what, in Vector3D<double> at, Quaternion turn, in ShipHull hull)
    {
        if (what.On.Length == 0 || what.Height > 4.0) return;
        var planet = _bodies.PlanetOf(what.On);
        if (planet == Entity.Null) return;
        var ground = _ground.Of(planet.Get<PlanetComponent>());
        var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());

        var invTurn = Quaternion.Inverse(frame.TurnFloat);
        var bottomWorld = at + Vector3.Transform(new Vector3(hull.Center.X, hull.Center.Y - hull.Half.Y, hull.Center.Z), turn).ToDouble();
        var localRot = Quaternion.Normalize(invTurn * turn);
        var axX = Vector3.Transform(Vector3.UnitX, localRot).ToDouble();
        var axY = Vector3.Transform(Vector3.UnitY, localRot).ToDouble();
        var axZ = Vector3.Transform(Vector3.UnitZ, localRot).ToDouble();
        var localCenter = frame.In(bottomWorld) - axY * 0.05;

        double halfX = Math.Max(2.0, hull.Half.X + 1.4);
        double halfZ = Math.Max(2.0, hull.Half.Z + 1.4);
        double blend = Math.Clamp(Math.Max(halfX, halfZ) * 0.38, 4.5, 16.0);
        double corner = Math.Clamp(Math.Min(halfX, halfZ) * 0.25, 0.8, 4.0);
        var pad = new TerrainGradePad(localCenter, axY, axX, axZ, halfX, halfZ, blend, ground.Radius, TerrainGradePad.PriorityStamp, corner);

        int ownerId = (stampId & 0x0FFFFFFF) | 0x40000000;
        ground.SetGradePads(ownerId, new[] { pad });
        _gradedStamps[stampId] = (ground, ownerId);
    }

    /// <summary>The marker stands where the level is, so that whoever lists or picks stamps finds it.</summary>
    private void Pin(Entity stamp, in Vector3D<double> at, Quaternion turn)
    {
        if (stamp.Get<LevelStampComponent>().On.Length > 0) _maps.Place(stamp, at, turn);
    }

    /// <summary>In the editor no map begins, so the stamps in a stamped level are told here.</summary>
    private void Begun(List<Entity> spawned, bool mapInit)
    {
        if (mapInit) return;
        foreach (var e in spawned)
            if (e.IsAlive() && e.Has<LevelStampComponent>()) { Begin(e, false); Load(e, out _); }
    }

    // ------------------------------------------------------------------ afterwards

    /// <summary>All stamps of the map itself, in the order they were made.</summary>
    public List<Entity> All()
    {
        var all = new List<Entity>();
        Core.World.Query(in Stamps, (Entity e) => { if (MapSystem.StampOf(e) == 0) all.Add(e); });
        return all.OrderBy(e => e.Get<LevelStampStateComponent>().Id).ToList();
    }

    public Entity Find(int id)
    {
        var found = Entity.Null;
        Core.World.Query(in Stamps, (Entity e, ref LevelStampStateComponent state) => { if (state.Id == id) found = e; });
        return found;
    }

    /// <summary>Where someone who goes to a stamp comes out: at a player spawn of its level, or on top of it.</summary>
    public bool TryEntrance(Entity stamp, out Vector3D<double> at, out string error)
    {
        at = default;
        if (!Load(stamp, out error)) return false;
        var state = stamp.Get<LevelStampStateComponent>();
        var site = _maps.FindSpawn(SpawnKind.Player, state.Slot, state.Id);
        bool none = site.Position == _spaces.Map.Middle(state.Slot) + new Vector3D<double>(0, 2, 0);
        at = none ? state.At + Vector3.Transform(state.Hull.Center + Vector3.UnitY * (state.Hull.Half.Y + 0.5f), state.Turn).ToDouble() : site.Position;
        return true;
    }

    /// <summary>Takes a stamp and what it brought away. Not while a player is in it, unless <paramref name="force"/>.</summary>
    public bool Remove(Entity stamp, out string error, bool force = false)
    {
        error = string.Empty;
        if (!stamp.IsAlive() || !stamp.Has<LevelStampStateComponent>()) { error = "There is no such stamp."; return false; }
        if (!force && Occupied(stamp)) { error = "A player is in it."; return false; }
        var stamps = With(stamp);
        var ids = stamps.Select(s => s.Get<LevelStampStateComponent>().Id).ToHashSet();
        // Its own spaces go with everything loose in them.
        var gone = new HashSet<Entity>(stamps);
        var slots = stamps.Select(s => s.Get<LevelStampStateComponent>()).Where(s => s.Loaded && _spaces.EntityOf(s.Slot) is var space && space != Entity.Null && ids.Contains(MapSystem.StampOf(space))).Select(s => s.Slot).ToHashSet();
        Core.World.Query(in Brought, (Entity e, ref MapEntityComponent tag) => { if (ids.Contains(tag.Stamp)) gone.Add(e); });
        if (slots.Count > 0)
            Core.World.Query(new QueryDescription().WithAll<TransformComponent>(), (Entity e) =>
            {
                if (!e.Has<ParentComponent>() && !e.Has<GhostComponent>() && slots.Contains(_spaces.SlotOf(e)) && !(e.Has<CombatMovementComponent>() && e.Get<CombatMovementComponent>().PlayerControlled)) gone.Add(e);
            });
        foreach (var e in gone) if (e.IsAlive()) DespawnEntity(e);
        foreach (int id in ids)
        {
            _chains.Remove(id);
            if (_gradedStamps.Remove(id, out var graded))
                graded.Ground.ClearGradePads(graded.OwnerId);
        }
        _bodies.Look();
        return true;
    }

    /// <summary>A stamp and all stamps in it.</summary>
    private List<Entity> With(Entity stamp)
    {
        var stamps = new List<Entity> { stamp };
        for (int i = 0; i < stamps.Count; i++)
        {
            int outer = stamps[i].Get<LevelStampStateComponent>().Id;
            Core.World.Query(in Stamps, (Entity e) => { if (MapSystem.StampOf(e) == outer) stamps.Add(e); });
        }
        return stamps;
    }

    /// <summary>Whether a player is in a stamp, or in one in it.</summary>
    public bool Occupied(Entity stamp)
    {
        var stamps = With(stamp);
        bool someone = false;
        Core.World.Query(in People, (ref CombatMovementComponent move, ref TransformComponent t) =>
        {
            if (!move.PlayerControlled) return;
            foreach (var s in stamps) someone |= Holds(s.Get<LevelStampStateComponent>(), t.Position);
        });
        return someone;
    }

    /// <summary>Whether a point is in the box round a stamped level.</summary>
    public bool Holds(in LevelStampStateComponent state, in Vector3D<double> point)
    {
        if (!state.Loaded || _spaces.SlotAt(point) != state.Slot) return false;
        return state.Hull.Holds(new SpacePose(state.At, Wide(state.Turn)).Back.Of(point), Rules.StampMargin);
    }
}
