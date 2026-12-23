using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Gravity;

/// <summary>
/// Answers what the gravity is somewhere: which way, and how strong in g. Machines win over worlds, and the smaller of two
/// machines or worlds that overlap wins. With no world at all it is flat ground, with 1 g toward -Y.
/// </summary>
public sealed class GravityField
{
    private readonly List<GravityPlanet> _planets = [];
    private readonly List<GravityRoom> _rooms = [];

    public bool OnWorlds => _planets.Count > 0;

    /// <summary>Replaces everything that pulls.</summary>
    public void Set(IEnumerable<GravityPlanet> planets, IEnumerable<GravityRoom> rooms)
    {
        _planets.Clear();
        _planets.AddRange(planets);
        _rooms.Clear();
        _rooms.AddRange(rooms.OrderByDescending(r => r.Volume));
    }

    /// <summary>The pull, in g.</summary>
    public Vector3 At(in Vector3D<double> at)
    {
        Vector3 pull = OfWorlds(at);
        foreach (var room in _rooms)
        {
            float share = room.ShareAt(at);
            if (share > 0f) pull = Vector3.Lerp(pull, room.Pull, share);
        }
        return pull;
    }

    private Vector3 OfWorlds(in Vector3D<double> at)
    {
        if (_planets.Count == 0) return -Vector3.UnitY;
        double reach = double.PositiveInfinity, nearest = double.PositiveInfinity;
        Vector3 pull = Vector3.Zero;
        foreach (var planet in _planets)
        {
            var toward = planet.Center - at;
            double distance = toward.Length;
            if (distance > planet.Reach || distance < 1e-6 || planet.Reach > reach || planet.Reach == reach && distance >= nearest) continue;
            (reach, nearest) = (planet.Reach, distance);
            pull = (toward / distance).ToFloat() * planet.Strength;
        }
        return pull;
    }
}
