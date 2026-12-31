using Asswipe.Shared.Prototypes.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>
/// Where everything in a <see cref="SolarSystemPrototype"/> is at a time, worked out and never stepped. Metres and seconds from the
/// body in the middle, with +Y north of the plane the paths are measured from.
/// </summary>
public sealed class SolarSystem
{
    private const double Km = 1000.0, Degree = Math.PI / 180.0;

    private readonly SkyBody[] _bodies;
    private readonly int[] _around;
    private readonly Orbit[] _orbits;
    private readonly double[] _sizes;

    public SolarSystem(SolarSystemPrototype from, IReadOnlyList<Asswipe.Shared.Components.Space.SkyOrbit>? states = null)
    {
        _bodies = from.Bodies.ToArray();
        _around = new int[_bodies.Length];
        _orbits = new Orbit[_bodies.Length];
        _sizes = new double[_bodies.Length];
        for (int i = 0; i < _bodies.Length; i++)
        {
            var body = _bodies[i];
            _around[i] = Array.FindIndex(_bodies, 0, i, b => b.Id == body.Around);
            if (body.Around.Length > 0 && _around[i] < 0) throw new InvalidOperationException($"{from.ID}: '{body.Id}' goes round '{body.Around}', which isn't listed before it.");
            if (_around[i] >= 0)
                _orbits[i] = Orbit.Of((_bodies[_around[i]].Mu + body.Mu) * Km * Km * Km, body.Distance * Km, body.Eccentricity, body.Inclination, body.Node, body.Periapsis, body.MeanAnomaly);
            _sizes[i] = body.Distance * Km;
            if (states?.FirstOrDefault(s => s.Body == body.Id) is { } state)
            {
                _orbits[i] = new Orbit(state.Position, state.Velocity, _orbits[i].Mu, state.Epoch);
                if (_around[i] >= 0)
                {
                    var (low, high) = _orbits[i].Range;
                    _sizes[i] = double.IsFinite(high) ? (low + high) * 0.5 : state.Position.Length;
                }
            }
        }
    }

    public IReadOnlyList<SkyBody> Bodies => _bodies;

    public int IndexOf(string id) => Array.FindIndex(_bodies, b => b.Id == id);

    public Orbit OrbitOf(int body) => _orbits[body];

    /// <summary>What a body goes round, or -1.</summary>
    public int Around(int body) => _around[body];

    public (Vector3D<double> Position, Vector3D<double> Velocity) At(int body, double time)
    {
        var (position, velocity) = (Vector3D<double>.Zero, Vector3D<double>.Zero);
        for (; body >= 0; body = _around[body])
        {
            var (p, v) = _orbits[body].At(time);
            (position, velocity) = (position + p, velocity + v);
        }
        return (position, velocity);
    }

    /// <summary>How far from a body it, and not what it goes round, does the pulling (m).</summary>
    public double Reach(int body) => _around[body] < 0 ? double.PositiveInfinity
        : _sizes[body] * Math.Pow(_bodies[body].Mu / _bodies[_around[body]].Mu, 0.4);

    /// <summary>How much farther than its <see cref="Reach"/> a body keeps what it already has, so that nothing goes to and fro at the edge.</summary>
    private const double Keeps = 1.05;

    /// <summary>The one body that pulls the most at a place.</summary>
    /// <param name="held">The one that did until now, or -1.</param>
    public int Pulls(in Vector3D<double> at, double time, int held = -1)
    {
        int found = -1;
        double reach = double.PositiveInfinity;
        for (int i = 0; i < _bodies.Length; i++)
        {
            double own = Reach(i);
            if (found >= 0 && own >= reach || (at - At(i, time).Position).Length > (i == held ? own * Keeps : own)) continue;
            (found, reach) = (i, own);
        }
        return found;
    }

    /// <summary>The pull of a body on something this far from its middle, in the system's axes (m/s^2).</summary>
    public Vector3D<double> Pull(int body, in Vector3D<double> from) => OtherPulls.Of(_bodies[body].Mu * Km * Km * Km, _bodies[body].Radius * Km, from);

    /// <summary>What all the others do near a body.</summary>
    public OtherPulls Others(int body, double time)
    {
        var falls = Vector3D<double>.Zero;
        for (int i = body; _around[i] >= 0; i = _around[i]) falls += OtherPulls.Of(_orbits[i].Mu, 0.0, _orbits[i].At(time).Position);
        var others = new (Vector3D<double>, double, double)[_bodies.Length - 1];
        for (int i = 0, at = 0; i < _bodies.Length; i++)
            if (i != body) others[at++] = (Between(body, i, time), _bodies[i].Mu * Km * Km * Km, _bodies[i].Radius * Km);
        return new OtherPulls(falls, others);
    }

    /// <summary>The turn from a body's own axes (+Y its north pole, +X longitude 0) to the system's.</summary>
    public Quaternion<double> Turned(int body, double time)
    {
        var b = _bodies[body];
        double spin = b.Facing * Degree;
        if (b.Turn != 0.0) spin += Math.Tau * Math.IEEERemainder(time / (b.Turn * 3600.0), 1.0);
        else if (_around[body] >= 0)
        {
            // It turns once each time round, at an even speed, so its face rocks a little on a stretched path.
            var orbit = _orbits[body];
            var toward = -orbit.Position;
            spin += Math.Atan2(-toward.Z, toward.X) + Math.Tau * Math.IEEERemainder(time / orbit.Period, 1.0);
        }
        var lean = Quaternion<double>.CreateFromAxisAngle(new Vector3D<double>(Math.Cos(b.TiltToward * Degree), 0.0, -Math.Sin(b.TiltToward * Degree)), -b.Tilt * Degree);
        return Quaternion<double>.Normalize(lean * Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitY, spin));
    }

    /// <summary>
    /// The turn from a map's axes to the system's, for a map that lies on the surface of a body: +Y up, +X east and -Z north.
    /// </summary>
    public Quaternion<double> Standing(int body, double latitude, double longitude, double time) =>
        Quaternion<double>.Normalize(Turned(body, time) * Level(latitude, longitude));

    /// <summary>The same, to the axes of the body, which turn with it.</summary>
    public static Quaternion<double> Level(double latitude, double longitude) =>
        Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitY, (longitude + 90.0) * Degree)
        * Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitX, (90.0 - latitude) * Degree);

    /// <summary>The other way: where on a body a direction from its middle points (degrees).</summary>
    public static (double Latitude, double Longitude) Coordinates(in Vector3D<double> way) =>
        (Math.Asin(Math.Clamp(way.Y, -1.0, 1.0)) / Degree, Math.IEEERemainder(Math.Atan2(way.X, way.Z) / Degree - 90.0, 360.0));

    // ------------------------------------------------------------------ levels: a map, its planet, the sun

    /// <summary>A point of a map that lies over a body.</summary>
    /// <param name="height">How high the middle of the map is over the ground (m).</param>
    /// <param name="point">From the middle of the map, in its axes.</param>
    public BodyPlace PlaceOn(int body, double latitude, double longitude, double height, in Vector3D<double> point) =>
        new(body, Vector3D.Transform(point + Vector3D<double>.UnitY * (_bodies[body].Radius * Km + height), Level(latitude, longitude)));

    /// <summary>From the body in the middle, in the system's axes.</summary>
    public Vector3D<double> FromSun(in BodyPlace place, double time) => At(place.Body, time).Position + Vector3D.Transform(place.At, Turned(place.Body, time));

    /// <summary>
    /// From one place to another, in the system's axes. It only goes as far up as the first body both are around, so a moon and its
    /// planet are never counted from the sun.
    /// </summary>
    public Vector3D<double> Between(in BodyPlace from, in BodyPlace to, double time) => from.Body == to.Body
        ? Vector3D.Transform(to.At - from.At, Turned(from.Body, time))
        : Between(from.Body, to.Body, time) + Vector3D.Transform(to.At, Turned(to.Body, time)) - Vector3D.Transform(from.At, Turned(from.Body, time));

    /// <summary>From the middle of one body to that of another.</summary>
    public Vector3D<double> Between(int from, int to, double time)
    {
        var way = Vector3D<double>.Zero;
        // What a body goes round is listed before it, so the later one of the two is never around the other's parents.
        while (from != to)
        {
            if (from > to) { way -= _orbits[from].At(time).Position; from = _around[from]; }
            else { way += _orbits[to].At(time).Position; to = _around[to]; }
            if (from < 0 || to < 0) break;
        }
        return way;
    }
}
