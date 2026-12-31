using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>Stamps of a map that is being edited: where each is, and what moving or turning it changes in the map.</summary>
public sealed class EditorStampSystem : EntitySystem
{
    [Dependency] private MapPatchSystem _patch = default!;
    [Dependency] private LevelStampSystem _stamps = default!;
    [Dependency] private SolarBodySystem _bodies = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private MapSystem _maps = default!;

    /// <summary>How long (s) a place that was worked out is good for. Moons go on.</summary>
    private const double Fresh = 0.5;
    private const int PathPoints = 96;

    private sealed record Known(string Written, double At, bool Fine, int Slot, Vector3D<double> Place, Quaternion Turn, ShipHull Hull, List<Vector3D<double>> Path);
    private readonly Dictionary<MapEntity, Known> _known = new();

    public override void Update(float deltaTime)
    {
        // Entries of maps that were closed.
        if (_known.Count > 0 && _maps.Current is { } doc) foreach (var entry in _known.Keys.Where(e => !doc.Entities.Contains(e)).ToList()) _known.Remove(entry);
    }

    /// <summary>What the map says of a stamp. One that moves is where it sets out, whatever it did since.</summary>
    private Known Look(MapEntity entry)
    {
        string written = MapSerializer.Write(entry);
        double now = Core.NetworkMessageManager.Clock.Now.TotalSeconds;
        if (_known.TryGetValue(entry, out var known) && known.Written == written && now - known.At < Fresh) return known;
        var path = new List<Vector3D<double>>();
        var stands = Proto.Get<TransformComponent>(entry);
        stands.Rotation = MapMath.Euler(Proto.GetEuler(entry));
        bool fine = _stamps.TryPreview(Proto.Get<LevelStampComponent>(entry), stands, PathPoints, path, out int slot, out var at, out var turn, out var hull, out _);
        return _known[entry] = new Known(written, now, fine || at != default, slot, at, turn, hull, path);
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
    public List<Vector3D<double>> Path(MapEntity entry)
    {
        var known = Look(entry);
        return known.Path.Count > 0 && _ships.Between(known.Slot, 0, out var pose) ? known.Path.Select(p => pose.Of(p)).ToList() : [];
    }

    /// <summary>What is wrong with a stamp, or nothing.</summary>
    public bool Refused(MapEntity entry) => _patch.EntityOf(entry.Uid) is var live && live != Entity.Null && live.Has<LevelStampStateComponent>() && live.Get<LevelStampStateComponent>().Refused;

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
        if (!known.Fine || !_ships.Between(0, known.Slot, out var into)) return;
        var from = known.Place;
        var there = into.Of(to);
        if (!_bodies.TryCoordinates(there, out string body, out double lat, out double lon, out double high) || body != what.On
            || !_bodies.TryCoordinates(from, out _, out _, out _, out double was)) return;
        // A straight way along the ground ends a little over it, because the ground is round. That is no change of height.
        double way = (there - from).Length, bend = way * way / (2.0 * _bodies.PlanetOf(body).Get<PlanetComponent>().Radius);
        double added = Math.Round(high - was, 3);
        Proto.Edit(entry, (ref LevelStampComponent s) =>
        {
            (s.Latitude, s.Longitude) = (Math.Round(lat, 7), Math.Round(lon, 7));
            if (Math.Abs(added) > bend * 1.1 + 0.005) s.Height += added;
        });
    }

    /// <summary>Drag over the stamp's altitude sphere, in its planet's rotating frame.</summary>
    public bool DragSurface(MapEntity entry, Vector3D<double> origin, Vector3 ray)
    {
        var known = Look(entry);
        if (!known.Fine || !_ships.Between(0, known.Slot, out var into) ||
            !_bodies.TryPlanet(known.Slot, out string body, out var frame) ||
            body != Proto.Get<LevelStampComponent>(entry).On) return false;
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
        float best = 12f;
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
    public void Turn(MapEntity entry, float degrees) =>
        Proto.Edit(entry, (ref LevelStampComponent s) => s.Heading = (float)Math.IEEERemainder(s.Heading - degrees, 360.0));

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
