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

    public SolarSystem(SolarSystemPrototype from)
    {
        _bodies = from.Bodies.ToArray();
        _around = new int[_bodies.Length];
        _orbits = new Orbit[_bodies.Length];
        for (int i = 0; i < _bodies.Length; i++)
        {
            var body = _bodies[i];
            _around[i] = Array.FindIndex(_bodies, 0, i, b => b.Id == body.Around);
            if (body.Around.Length > 0 && _around[i] < 0) throw new InvalidOperationException($"{from.ID}: '{body.Id}' goes round '{body.Around}', which isn't listed before it.");
            if (_around[i] >= 0)
                _orbits[i] = Orbit.Of((_bodies[_around[i]].Mu + body.Mu) * Km * Km * Km, body.Distance * Km, body.Eccentricity, body.Inclination, body.Node, body.Periapsis, body.MeanAnomaly);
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
        for (; body >= 0 && _around[body] >= 0; body = _around[body])
        {
            var (p, v) = _orbits[body].At(time);
            (position, velocity) = (position + p, velocity + v);
        }
        return (position, velocity);
    }

    /// <summary>How far from a body it, and not what it goes round, does the pulling (m).</summary>
    public double Reach(int body) => _around[body] < 0 ? double.PositiveInfinity
        : _bodies[body].Distance * Km * Math.Pow(_bodies[body].Mu / _bodies[_around[body]].Mu, 0.4);

    /// <summary>The one body that pulls at a place.</summary>
    public int Pulls(in Vector3D<double> at, double time)
    {
        int found = -1;
        double reach = double.PositiveInfinity;
        for (int i = 0; i < _bodies.Length; i++)
        {
            double own = Reach(i);
            if (found >= 0 && own >= reach || (at - At(i, time).Position).Length > own) continue;
            (found, reach) = (i, own);
        }
        return found;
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
    public Quaternion<double> Standing(int body, double latitude, double longitude, double time)
    {
        var level = Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitY, (longitude + 90.0) * Degree)
                    * Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitX, (90.0 - latitude) * Degree);
        return Quaternion<double>.Normalize(Turned(body, time) * level);
    }
}
