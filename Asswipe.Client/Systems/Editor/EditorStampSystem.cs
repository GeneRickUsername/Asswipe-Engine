using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>One-click orbital / surface presets for a selected <see cref="LevelStampComponent"/>.</summary>
public enum StampOrbitPreset : byte { SnapGround, Circularize, Equatorial, Polar, Retrograde, Boost10, Brake10 }

/// <summary>Live orbital telemetry computed for a stamped level in the Map Editor.</summary>
public readonly record struct StampTelemetry(
    bool Moves,
    string Body,
    double LowMeters,
    double HighMeters,
    double MaxTerrainMeters,
    double PeriodSeconds,
    double SpeedMetersPerSec,
    double Eccentricity,
    double InclinationDegrees,
    bool Crashes,
    bool Escapes,
    Vector3D<double> Periapsis,
    Vector3D<double> Apoapsis,
    Vector3D<double> VelocityWorld);

/// <summary>Stamps of a map that is being edited: where each is, and what moving or turning it changes in the map.</summary>
public sealed class EditorStampSystem : EntitySystem
{
    [Dependency] private MapPatchSystem _patch = default!;
    [Dependency] private LevelStampSystem _stamps = default!;
    [Dependency] private SolarBodySystem _bodies = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private MapSystem _maps = default!;

    /// <summary>How much solar simulation time (s) may elapse before moving orbital previews refresh.</summary>
    private const double FreshSimSeconds = 0.5;
    private const int PathPoints = 96;

    private sealed record Known(
        ulong Fingerprint,
        double SkyTime,
        bool Fine,
        int Slot,
        Vector3D<double> Place,
        Quaternion Turn,
        ShipHull Hull,
        List<Vector3D<double>> Path,
        bool HasTelemetry,
        StampTelemetry Telemetry);

    private readonly Dictionary<MapEntity, Known> _known = new();

    public override void Update(float deltaTime)
    {
        // Entries of maps that were closed.
        if (_known.Count > 0 && _maps.Current is { } doc) foreach (var entry in _known.Keys.Where(e => !doc.Entities.Contains(e)).ToList()) _known.Remove(entry);
    }

    public void Invalidate(MapEntity entry) => _known.Remove(entry);

    private static ulong HashEntry(MapEntity entry)
    {
        ulong h = 14695981039346656037ul;
        static void Mix(ref ulong acc, ulong v) { acc ^= v; acc *= 1099511628211ul; }
        static void MixStr(ref ulong acc, string? s)
        {
            if (s == null) { Mix(ref acc, 0ul); return; }
            for (int i = 0; i < s.Length; i++) Mix(ref acc, s[i]);
            Mix(ref acc, (ulong)s.Length);
        }
        static void MixObj(ref ulong acc, object? obj)
        {
            switch (obj)
            {
                case null: Mix(ref acc, 0xA5A5ul); break;
                case string s: MixStr(ref acc, s); break;
                case bool b: Mix(ref acc, b ? 1ul : 2ul); break;
                case int iv: Mix(ref acc, unchecked((ulong)iv)); break;
                case long lv: Mix(ref acc, unchecked((ulong)lv)); break;
                case float fv: Mix(ref acc, (ulong)BitConverter.SingleToInt32Bits(fv)); break;
                case double dv: Mix(ref acc, (ulong)BitConverter.DoubleToInt64Bits(dv)); break;
                case Dictionary<string, object> dict:
                    Mix(ref acc, (ulong)dict.Count);
                    foreach (var kv in dict)
                    {
                        MixStr(ref acc, kv.Key);
                        MixObj(ref acc, kv.Value);
                    }
                    break;
                case System.Collections.IList list:
                    Mix(ref acc, (ulong)list.Count);
                    for (int i = 0; i < list.Count; i++) MixObj(ref acc, list[i]);
                    break;
                default:
                    Mix(ref acc, unchecked((ulong)obj.GetHashCode()));
                    break;
            }
        }

        Mix(ref h, unchecked((ulong)entry.Uid));
        MixStr(ref h, entry.Proto);
        MixObj(ref h, entry.Components);
        return h;
    }

    /// <summary>What the map says of a stamp. One that moves is where it sets out, whatever it did since.</summary>
    private Known Look(MapEntity entry)
    {
        ulong fp = HashEntry(entry);
        double skyTime = _bodies.TrySky(out _, out double t, out _) ? t : 0.0;
        if (_known.TryGetValue(entry, out var known) && known.Fingerprint == fp && Math.Abs(skyTime - known.SkyTime) < FreshSimSeconds)
            return known;
        var path = new List<Vector3D<double>>();
        var what = Proto.Get<LevelStampComponent>(entry);
        var stands = Proto.Get<TransformComponent>(entry);
        stands.Rotation = MapMath.Euler(Proto.GetEuler(entry));
        bool fine = _stamps.TryPreview(what, stands, PathPoints, path, out int slot, out var at, out var turn, out var hull, out _);

        bool hasTelemetry = false;
        StampTelemetry telemetry = default;
        if (what.Moves && _stamps.TryOrbitDetails(what, stands, PathPoints, path, out int oSlot, out var oAt, out var oTurn, out var oHull,
                out double low, out double high, out double maxElev, out double period, out double ecc, out double inc,
                out var peri, out var apo, out var velW, out bool crashes))
        {
            // Even when an orbit crashes into terrain, still keep its position & red path visible for the editor!
            if (!fine && oAt != default) (slot, at, turn, hull) = (oSlot, oAt, oTurn, oHull);
            hasTelemetry = true;
            telemetry = new StampTelemetry(
                Moves: true,
                Body: what.On,
                LowMeters: low,
                HighMeters: high,
                MaxTerrainMeters: maxElev,
                PeriodSeconds: period,
                SpeedMetersPerSec: what.Velocity.Length(),
                Eccentricity: ecc,
                InclinationDegrees: inc,
                Crashes: crashes,
                Escapes: !double.IsFinite(period),
                Periapsis: peri,
                Apoapsis: apo,
                VelocityWorld: velW);
        }
        return _known[entry] = new Known(fp, skyTime, fine || at != default, slot, at, turn, hull, path, hasTelemetry, telemetry);
    }

    /// <summary>Where the map puts the level of a stamp, seen from the map's own space, and the box round it.</summary>
    public bool TryWhere(MapEntity entry, out Vector3D<double> at, out Quaternion turn, out ShipHull hull)
    {
        var known = Look(entry);
        (at, turn, hull) = (known.Place, known.Turn, known.Hull);
        if (!known.Fine || !_ships.Between(known.Slot, 0, out var pose)) return false;
        (at, turn) = (pose.Of(at), Quaternion.Normalize(pose.TurnFloat * turn));
        return true;
    }

    /// <summary>Live orbital telemetry of a stamp, with Pe/Ap and velocity transformed into space 0.</summary>
    public bool TryTelemetry(MapEntity entry, out StampTelemetry telemetry)
    {
        var known = Look(entry);
        telemetry = known.Telemetry;
        if (!known.HasTelemetry || !_ships.Between(known.Slot, 0, out var pose)) return false;
        telemetry = telemetry with
        {
            Periapsis = pose.Of(telemetry.Periapsis),
            Apoapsis = telemetry.Escapes ? default : pose.Of(telemetry.Apoapsis),
            VelocityWorld = Vector3D.Transform(telemetry.VelocityWorld, pose.Turn)
        };
        return true;
    }

    /// <summary>Where a stamp that moves is by now.</summary>
    public bool TryNow(MapEntity entry, out Vector3D<double> at, out Quaternion turn, out ShipHull hull)
    {
        (at, turn, hull) = (default, Quaternion.Identity, default);
        var live = _patch.EntityOf(entry.Uid);
        if (!Proto.Get<LevelStampComponent>(entry).Moves || live == Entity.Null || !live.Has<LevelStampStateComponent>() || !_stamps.TryPlace(live, out int slot, out at, out turn, out hull, out _)) return false;
        if (!_ships.Between(slot, 0, out var pose)) return false;
        (at, turn) = (pose.Of(at), Quaternion.Normalize(pose.TurnFloat * turn));
        return true;
    }

    /// <summary>The way a stamp goes round its body, seen from the map's own space.</summary>
    public IReadOnlyList<Vector3D<double>> Path(MapEntity entry)
    {
        var known = Look(entry);
        if (known.Path.Count == 0 || !_ships.Between(known.Slot, 0, out var pose)) return Array.Empty<Vector3D<double>>();
        if (known.Slot == 0) return known.Path;
        var outPath = new List<Vector3D<double>>(known.Path.Count);
        for (int i = 0; i < known.Path.Count; i++) outPath.Add(pose.Of(known.Path[i]));
        return outPath;
    }

    /// <summary>What is wrong with a stamp, or nothing.</summary>
    public bool Refused(MapEntity entry)
    {
        if (TryTelemetry(entry, out var t) && t.Crashes) return true;
        return _patch.EntityOf(entry.Uid) is var live && live != Entity.Null && live.Has<LevelStampStateComponent>() && live.Get<LevelStampStateComponent>().Refused;
    }

    /// <summary>Applies a one-click orbital or surface preset to a stamp and returns a short status message.</summary>
    public bool ApplyPreset(MapEntity entry, StampOrbitPreset preset, out string message)
    {
        var what = Proto.Get<LevelStampComponent>(entry);
        string body = what.On.Length > 0 ? what.On : _bodies.TryPlanet(0, out string home, out _) ? home : _bodies.AllBodies().FirstOrDefault() ?? string.Empty;

        if (preset == StampOrbitPreset.SnapGround)
        {
            Proto.Edit(entry, (ref LevelStampComponent s) =>
            {
                if (s.On.Length == 0 && body.Length > 0) s.On = body;
                s.Height = 0.0;
                s.Velocity = Vector3.Zero;
            });
            Invalidate(entry);
            message = $"Snapped {what.Level} to ground (Height = 0, locked).";
            return true;
        }

        if (body.Length == 0) { message = "No celestial body in this map to orbit."; return false; }

        double minSafe = SafeOrbitAltitude(body);
        double height = what.Height;
        if (preset is StampOrbitPreset.Circularize or StampOrbitPreset.Equatorial or StampOrbitPreset.Polar or StampOrbitPreset.Retrograde)
        {
            if (height < minSafe) height = minSafe;
        }
        double round = _stamps.RoundSpeed(body, height);
        if (round <= 0.0) { message = $"Body '{body}' has no gravity for an orbit."; return false; }

        Vector3 nextVel = what.Velocity;
        switch (preset)
        {
            case StampOrbitPreset.Circularize:
            {
                var dir = what.Velocity with { Y = 0f };
                dir = dir.LengthSquared() > 1e-6f ? Vector3.Normalize(dir) : Vector3.UnitX;
                nextVel = dir * (float)Math.Round(round, 3);
                break;
            }
            case StampOrbitPreset.Equatorial:
                nextVel = new Vector3((float)Math.Round(round, 3), 0f, 0f);
                break;
            case StampOrbitPreset.Polar:
                nextVel = new Vector3(0f, 0f, (float)Math.Round(round, 3));
                break;
            case StampOrbitPreset.Retrograde:
                nextVel = new Vector3(-(float)Math.Round(round, 3), 0f, 0f);
                break;
            case StampOrbitPreset.Boost10:
                nextVel = what.Velocity.LengthSquared() > 1e-4f
                    ? what.Velocity * 1.10f
                    : new Vector3((float)Math.Round(round * 1.10, 3), 0f, 0f);
                if (height < minSafe) height = minSafe;
                break;
            case StampOrbitPreset.Brake10:
                nextVel = what.Velocity.LengthSquared() > 1e-4f
                    ? what.Velocity * 0.90f
                    : new Vector3((float)Math.Round(round * 0.90, 3), 0f, 0f);
                break;
        }

        Proto.Edit(entry, (ref LevelStampComponent s) =>
        {
            s.On = body;
            s.Height = Math.Round(height, 3);
            s.Velocity = new Vector3(MathF.Round(nextVel.X, 3), MathF.Round(nextVel.Y, 3), MathF.Round(nextVel.Z, 3));
        });
        Invalidate(entry);
        message = $"{what.Level} round {body}: h={height:0.#} m, v={nextVel.Length():0.#} m/s ({preset}).";
        return true;
    }

    /// <summary>Updates a stamp's orbital velocity vector from a world-space direction + desired speed (for 3D maneuver handle dragging).</summary>
    public bool SetVelocityWorld(MapEntity entry, Vector3D<double> velWorld)
    {
        var what = Proto.Get<LevelStampComponent>(entry);
        if (what.On.Length == 0 || !_bodies.TryBodyPoseInSpace0(what.On, out var centre, out var rot, out _, out _)) return false;
        if (!TryWhere(entry, out var at, out _, out _)) return false;
        var up = Vector3D.Normalize(at - centre);
        var north = Vector3D.Transform(Vector3D<double>.UnitY, rot);
        var east = Vector3D.Cross(north, up);
        east = east.Length < 1e-9 ? Vector3D.Normalize(Vector3D.Cross(up, Vector3D<double>.UnitX)) : Vector3D.Normalize(east);
        var localNorth = Vector3D.Cross(up, east);
        var v = new Vector3(
            MathF.Round((float)Vector3D.Dot(velWorld, east), 3),
            MathF.Round((float)Vector3D.Dot(velWorld, up), 3),
            MathF.Round((float)Vector3D.Dot(velWorld, localNorth), 3));
        Proto.Edit(entry, (ref LevelStampComponent s) => s.Velocity = v);
        Invalidate(entry);
        return true;
    }

    /// <summary>Safe default orbital altitude (m over body radius) clearing terrain with comfortable margin.</summary>
    public double SafeOrbitAltitude(string body)
    {
        if (_bodies.TryBodyPoseInSpace0(body, out _, out _, out double radius, out double maxElev))
            return Math.Max(Math.Ceiling((maxElev + 150.0) / 50.0) * 50.0, Math.Round(radius * 0.12 / 50.0) * 50.0);
        return 300.0;
    }

    /// <summary>Moves a stamp to a point: one on a body gets another latitude, longitude and height.</summary>
    public void Move(MapEntity entry, in Vector3D<double> to)
    {
        var what = Proto.Get<LevelStampComponent>(entry);
        if (what.On.Length == 0)
        {
            var place = to;
            Proto.Edit(entry, (ref TransformComponent t) => t.Position = place);
            return;
        }
        // Counted in the space of the body it is on.
        var known = Look(entry);
        if (known.Fine && _ships.Between(0, known.Slot, out var into))
        {
            var from = known.Place;
            var there = into.Of(to);
            if (_bodies.TryCoordinates(there, out string body, out double lat, out double lon, out double high) && body == what.On
                && _bodies.TryCoordinates(from, out _, out _, out _, out double was))
            {
                // A straight way along the ground ends a little over it, because the ground is round. That is no change of height.
                double way = (there - from).Length, bend = way * way / (2.0 * _bodies.PlanetOf(body).Get<PlanetComponent>().Radius);
                double added = Math.Round(high - was, 3);
                Proto.Edit(entry, (ref LevelStampComponent s) =>
                {
                    (s.Latitude, s.Longitude) = (Math.Round(lat, 7), Math.Round(lon, 7));
                    if (Math.Abs(added) > bend * 1.1 + 0.005) s.Height = Math.Round(s.Height + added, 3);
                });
                Invalidate(entry);
                return;
            }
        }
        // Fallback for distant moons / stars in space 0.
        if (_bodies.TryBodyPoseInSpace0(what.On, out var centre, out var rot, out double radius, out _))
        {
            var local = Vector3D.Transform(to - centre, Quaternion<double>.Conjugate(rot));
            double r = local.Length;
            if (r > 1.0)
            {
                var (lat, lon) = SolarSystem.Coordinates(local / r);
                double h = Math.Round(r - radius, 3);
                Proto.Edit(entry, (ref LevelStampComponent s) =>
                {
                    (s.Latitude, s.Longitude, s.Height) = (Math.Round(lat, 7), Math.Round(lon, 7), h);
                });
                Invalidate(entry);
            }
        }
    }

    /// <summary>Drag over the stamp's altitude sphere, in its planet's rotating frame (works on planets, moons, and stars).</summary>
    public bool DragSurface(MapEntity entry, Vector3D<double> origin, Vector3 ray)
    {
        var what = Proto.Get<LevelStampComponent>(entry);
        if (what.On.Length == 0) return false;
        var known = Look(entry);
        if (known.Fine && _ships.Between(0, known.Slot, out var into) &&
            _bodies.TryPlanet(known.Slot, out string body, out var frame) &&
            body == what.On)
        {
            var eye = frame.In(into.Of(origin));
            var dir = Vector3D.Normalize(frame.InWay(Vector3.Transform(ray, into.TurnFloat).ToDouble()));
            double radius = frame.In(known.Place).Length;
            double along = -Vector3D.Dot(eye, dir);
            var closest = eye + dir * along;
            double square = radius * radius - closest.LengthSquared;
            if (along <= 0 || square < 0 || radius < 1) return false;
            var hit = closest - dir * Math.Sqrt(square);
            var (lat, lon) = SolarSystem.Coordinates(hit / radius);
            Proto.Edit(entry, (ref LevelStampComponent s) =>
                (s.Latitude, s.Longitude) = (Math.Round(lat, 7), Math.Round(lon, 7)));
            Invalidate(entry);
            return true;
        }
        if (_bodies.TryBodyPoseInSpace0(what.On, out var centre, out var rot, out double rBody, out _))
        {
            var invRot = Quaternion<double>.Conjugate(rot);
            var eye = Vector3D.Transform(origin - centre, invRot);
            var dir = Vector3D.Normalize(Vector3D.Transform(ray.ToDouble(), invRot));
            double radius = Math.Max(1.0, rBody + what.Height);
            double along = -Vector3D.Dot(eye, dir);
            var closest = eye + dir * along;
            double square = radius * radius - closest.LengthSquared;
            if (along <= 0 || square < 0) return false;
            var hit = closest - dir * Math.Sqrt(square);
            var (lat, lon) = SolarSystem.Coordinates(hit / radius);
            Proto.Edit(entry, (ref LevelStampComponent s) =>
                (s.Latitude, s.Longitude) = (Math.Round(lat, 7), Math.Round(lon, 7)));
            Invalidate(entry);
            return true;
        }
        return false;
    }

    /// <summary>Drag a planet-anchored SpawnPoint over its planet surface sphere.</summary>
    public bool DragSpawnSurface(MapEntity entry, Vector3D<double> origin, Vector3 ray)
    {
        var sp = Proto.Get<SpawnPointComponent>(entry);
        if (string.IsNullOrWhiteSpace(sp.On)) return false;
        if (!_bodies.TryBodyPoseInSpace0(sp.On, out var centre, out var rot, out double rBody, out double maxElev)) return false;
        var invRot = Quaternion<double>.Conjugate(rot);
        var eye = Vector3D.Transform(origin - centre, invRot);
        var dir = Vector3D.Normalize(Vector3D.Transform(ray.ToDouble(), invRot));
        double radius = Math.Max(1.0, rBody + maxElev * 0.35 + sp.Height);
        double along = -Vector3D.Dot(eye, dir);
        var closest = eye + dir * along;
        double square = radius * radius - closest.LengthSquared;
        if (along <= 0 || square < 0) return false;
        var hit = closest - dir * Math.Sqrt(square);
        var (lat, lon) = SolarSystem.Coordinates(hit / radius);
        Proto.Edit(entry, (ref SpawnPointComponent s) =>
            (s.Latitude, s.Longitude) = (Math.Round(lat, 6), Math.Round(lon, 6)));
        return true;
    }

    public bool Visible(MapEntity entry, Vector3D<double> eye, Vector3D<double> at)
    {
        var known = Look(entry);
        if (!_bodies.TryPlanet(known.Slot, out string body, out var frame) ||
            !_ships.Between(known.Slot, 0, out var pose)) return true;
        var centre = pose.Of(frame.Middle);
        var path = at - eye;
        double t = Math.Clamp(Vector3D.Dot(centre - eye, path) / Math.Max(1e-9, path.LengthSquared), 0, 1);
        return (eye + path * t - centre).Length >= _bodies.PlanetOf(body).Get<PlanetComponent>().Radius - 0.1;
    }

    public MapEntity? PickMarker(IEnumerable<MapEntity> stamps, Vector3D<double> eye, Vector2 mouse)
    {
        MapEntity? result = null;
        float best = 14f;
        foreach (var entry in stamps)
        {
            if (!TryWhere(entry, out var at, out _, out _) || !Visible(entry, eye, at) ||
                !EditorViewport.TryProject(at, out var screen)) continue;
            float d = Vector2.Distance(screen, mouse);
            if (d < best) (best, result) = (d, entry);
        }
        return result;
    }

    /// <summary>Turns a stamp round its own up by some degrees.</summary>
    public void Turn(MapEntity entry, float degrees)
    {
        Proto.Edit(entry, (ref LevelStampComponent s) => s.Heading = (float)Math.IEEERemainder(s.Heading - degrees, 360.0));
        Invalidate(entry);
    }

    /// <summary>The stamp a ray goes through first.</summary>
    public MapEntity? Pick(IEnumerable<MapEntity> stamps, in Vector3D<double> origin, Vector3 way, float reach, out float distance)
    {
        (MapEntity? found, distance) = (null, reach);
        foreach (var entry in stamps)
        {
            if (!TryNow(entry, out var at, out var turn, out var hull) && !TryWhere(entry, out at, out turn, out hull)) continue;
            var middle = (at - origin).ToFloat() + Vector3.Transform(hull.Center, turn);
            if (MapMath.RayBox(Vector3.Zero, way, middle, turn, hull.Half, reach, out float d, out _) && d < distance) (found, distance) = (entry, d);
        }
        return found;
    }

    public static string Describe(in LevelStampComponent what) =>
        $"level {what.Level}" + (what.On.Length > 0 ? $" {(what.Moves ? "round" : "on")} {what.On}" : what.Moves ? ", flying" : "");

    /// <summary>How often a map stamps a level.</summary>
    public int Uses(MapDocument doc, string level) =>
        doc.Entities.Count(e => Proto.Has<LevelStampComponent>(e) && Proto.Get<LevelStampComponent>(e).Level.Equals(level, StringComparison.OrdinalIgnoreCase));
}
