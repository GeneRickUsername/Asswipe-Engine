using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>A planet, moon or star the Map Editor's view goes round: where it lies in the map, and how high its ground is.</summary>
/// <param name="Ground">Its ground, or null when it has none or it isn't worked out yet. Then it is a smooth ball.</param>
public readonly record struct MapGlobe(string Id, Vector3D<double> Middle, Quaternion<double> Turned, double Radius, PlanetGround? Ground)
{
    /// <summary>Nearer to a pole than this (degrees) the view doesn't go: north has no direction there.</summary>
    private const double Pole = 89.5;

    public Vector3D<double> Way(in Vector3D<double> at) =>
        Vector3D.Normalize(Vector3D.Transform(at - Middle, Quaternion<double>.Conjugate(Turned)));

    public Vector3D<double> At(in Vector3D<double> way, double fromMiddle) => Middle + Vector3D.Transform(way, Turned) * fromMiddle;

    public (double Latitude, double Longitude) Coordinates(in Vector3D<double> at) => SolarSystem.Coordinates(Way(at));

    /// <summary>East, up and north of a place as X, Y and -Z.</summary>
    public Quaternion<double> Level(in Vector3D<double> at)
    {
        var (latitude, longitude) = Coordinates(at);
        return Quaternion<double>.Normalize(Turned * SolarSystem.Level(latitude, longitude));
    }

    public static Vector3D<double> OffPole(in Vector3D<double> way)
    {
        var (latitude, longitude) = SolarSystem.Coordinates(way);
        return Math.Abs(latitude) <= Pole ? way
            : Vector3D.Transform(Vector3D<double>.UnitY, SolarSystem.Level(Math.Clamp(latitude, -Pole, Pole), longitude));
    }

    /// <summary>How high the land is (m over the radius).</summary>
    public double Land(in Vector3D<double> way) => Ground?.Underfoot(way) ?? 0.0;

    /// <summary>How high the land or the water over it is (m over the radius). Hills smaller than <paramref name="smallest"/> are left out.</summary>
    public double Top(in Vector3D<double> way, double smallest = 0.0)
    {
        if (Ground == null) return 0.0;
        double land = smallest > 0.0 ? Ground.At(way, smallest).Height : Ground.Underfoot(way);
        double water = Ground.WaterLevelAt(way);
        return double.IsNaN(water) ? land : Math.Max(land, water);
    }

    /// <summary>Where a ray comes down on the land or the water.</summary>
    public bool TryRay(in Vector3D<double> from, Vector3 way, out Vector3D<double> at)
    {
        at = default;
        var back = Quaternion<double>.Conjugate(Turned);
        var origin = Vector3D.Transform(from - Middle, back);
        var along = Vector3D.Normalize(Vector3D.Transform(way.ToDouble(), back));
        if (Ground == null)
        {
            if (!Sphere(origin, along, Radius, out double flat)) return false;
            at = from + Vector3D.Transform(along, Turned) * flat;
            return true;
        }
        bool hit = Ground.Ray(origin, along, origin.Length + Radius, out double far, out _);
        if (Ground.Climate.HasWater && Sphere(origin, along, Radius + Ground.SeaLevelMeters, out double sea) && (!hit || sea < far)
            && !float.IsNaN(Ground.WaterLevelAt(Vector3D.Normalize(origin + along * sea)))) (hit, far) = (true, sea);
        if (!hit) return false;
        at = from + Vector3D.Transform(along, Turned) * far;
        return true;
    }

    /// <summary>Whether the globe itself is between two points.</summary>
    public bool Hides(in Vector3D<double> eye, in Vector3D<double> at)
    {
        var path = at - eye;
        double t = Math.Clamp(Vector3D.Dot(Middle - eye, path) / Math.Max(1e-9, path.LengthSquared), 0.0, 1.0);
        // The lowest sea floor: a place on the near side never counts as hidden by its own hills.
        return (eye + path * t - Middle).Length < Radius + Math.Min(0.0, Ground?.Lowest ?? 0.0) - 1.0;
    }

    public static bool Sphere(in Vector3D<double> from, in Vector3D<double> way, double radius, out double far)
    {
        double b = Vector3D.Dot(from, way), root = b * b - from.LengthSquared + radius * radius;
        far = root < 0.0 ? -1.0 : -b - Math.Sqrt(root);
        return far > 0.0;
    }

    /// <summary>The globe a point of the map belongs to: the one it is nearest to for its size, within <paramref name="reach"/> radii of its middle.</summary>
    public static bool TryFind(SolarBodySystem bodies, GroundSystem grounds, RailsSystem rails, in Vector3D<double> at, double reach, out MapGlobe globe)
    {
        globe = default;
        string? best = null;
        double nearest = reach;
        foreach (string id in bodies.AllBodies())
        {
            if (!bodies.TryBodyPoseInSpace0(id, out var middle, out _, out double radius, out _) || radius < 1.0) continue;
            double off = (at - middle).Length / radius;
            if (off < nearest) (best, nearest) = (id, off);
        }
        return best != null && TryGet(bodies, grounds, best, out globe);
    }

    public static bool TryGet(SolarBodySystem bodies, GroundSystem grounds, string id, out MapGlobe globe)
    {
        globe = default;
        if (!bodies.TryBodyPoseInSpace0(id, out var middle, out var turned, out double radius, out _) || radius < 1.0) return false;
        var planet = bodies.PlanetOf(id);
        // A moon whose ground was opened has it in a space of its own; in the map it is only a ball.
        bool here = planet != Entity.Null && (planet.Get<TransformComponent>().Position - middle).Length < 1.0;
        globe = new MapGlobe(id, middle, turned, radius, here ? grounds.Soon(planet.Get<PlanetComponent>()) : null);
        return true;
    }
}
