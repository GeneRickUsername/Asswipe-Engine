using System.Numerics;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.YAML;
using Asswipe.Shared.Prototypes.Space;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Things in space follow a formula: it matches a careful simulation, never drifts, and puts the sun where it belongs.</summary>
public sealed class OrbitTests
{
    private const double Mu = 3.986004418e14, Hour = 3600.0, Day = 86400.0;
    private static readonly SolarSystem Sol = Load();

    private static SolarSystem Load()
    {
        var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Space"));
        return new SolarSystem(protos.Index<SolarSystemPrototype>("Sol"));
    }

    private static Vector3D<double> V(double x, double y, double z) => new(x, y, z);

    private static (Vector3D<double> P, Vector3D<double> V) Simulate(Vector3D<double> p, Vector3D<double> v, double seconds, double step)
    {
        static Vector3D<double> Pull(Vector3D<double> at) => at * (-Mu / (at.LengthSquared * at.Length));
        for (int i = (int)Math.Round(seconds / step); i > 0; i--)
        {
            var (v1, a1) = (v, Pull(p));
            var (v2, a2) = (v + a1 * (step / 2), Pull(p + v1 * (step / 2)));
            var (v3, a3) = (v + a2 * (step / 2), Pull(p + v2 * (step / 2)));
            var (v4, a4) = (v + a3 * step, Pull(p + v3 * step));
            p += (v1 + v2 * 2 + v3 * 2 + v4) * (step / 6);
            v += (a1 + a2 * 2 + a3 * 2 + a4) * (step / 6);
        }
        return (p, v);
    }

    [Theory]
    [InlineData(7660, 0)] // round
    [InlineData(9000, 1000)] // stretched
    [InlineData(12000, 500)] // never comes back
    [InlineData(2000, 100)] // falls
    public void ItMatchesACarefulSimulation(double along, double up)
    {
        var (p, v) = (V(6.78e6, 1e5, -2e5), V(up, along * 0.6, along * 0.8));
        double seconds = along < 5000 ? 400 : Hour;
        var simulated = Simulate(p, v, seconds, 0.25);
        var solved = new Orbit(p, v, Mu, 100).At(100 + seconds);
        Assert.InRange((solved.Position - simulated.P).Length, 0, 1e-3);
        Assert.InRange((solved.Velocity - simulated.V).Length, 0, 1e-6);
        // And back again.
        var back = new Orbit(solved.Position, solved.Velocity, Mu, 0).At(-seconds);
        Assert.InRange((back.Position - p).Length, 0, 1e-3);
    }

    [Fact]
    public void ItIsBackWhereItBeganAThousandRoundsLater()
    {
        var orbit = new Orbit(V(7e6, 0, 0), V(0, 3000, 7000), Mu, 0);
        Assert.InRange((orbit.At(orbit.Period * 1000).Position - orbit.Position).Length, 0, 0.01);
        Assert.InRange((orbit.At(orbit.Period * 1000 + 777).Position - orbit.At(777).Position).Length, 0, 0.01);
    }

    [Fact]
    public void TheSystemKeepsItsShape()
    {
        int sun = Sol.IndexOf("Sun"), earth = Sol.IndexOf("Earth"), moon = Sol.IndexOf("Moon");
        Assert.Equal(365.25, Sol.OrbitOf(earth).Period / Day, 0.1);
        Assert.Equal(27.3, Sol.OrbitOf(moon).Period / Day, 0.3);
        for (double day = 0; day < 400; day += 13)
        {
            double far = (Sol.At(moon, day * Day).Position - Sol.At(earth, day * Day).Position).Length;
            Assert.InRange(far, 3.62e8, 4.06e8);
        }
        Assert.InRange(Sol.Reach(earth), 9.0e8, 9.5e8);
        Assert.InRange(Sol.Reach(moon), 6.4e7, 6.8e7);
        var home = Sol.At(earth, 0).Position;
        Assert.Equal(earth, Sol.Pulls(home + V(1e7, 0, 0), 0));
        Assert.Equal(moon, Sol.Pulls(Sol.At(moon, 0).Position + V(0, 1e7, 0), 0));
        Assert.Equal(sun, Sol.Pulls(home * 0.5, 0));
    }

    private static Vector3D<double> SunFrom(double latitude, double longitude, double time)
    {
        int earth = Sol.IndexOf("Earth");
        var stands = Sol.Standing(earth, latitude, longitude, time);
        return Vector3D.Normalize(Vector3D.Transform(-Sol.At(earth, time).Position, Quaternion<double>.Conjugate(stands)));
    }

    [Fact]
    public void TheSunIsHighAtNoonRisesInTheEastAndSetsInTheWest()
    {
        // Time 0 is noon in Greenwich on 1 January 2000: the sun is over the south, near longitude 0.
        Assert.InRange(SunFrom(-23, 0, 0).Y, 0.99, 1.0);
        Assert.InRange(SunFrom(51.5, 0, 0).Z, 0.9, 1.0); // to the south of London
        Assert.True(SunFrom(0, 0, -5 * Hour) is { X: > 0.8, Y: > 0 } && SunFrom(0, 0, 5 * Hour) is { X: < -0.8, Y: > 0 } && SunFrom(0, 0, 12 * Hour).Y < -0.8);
        // Half a year on, the north pole has its day.
        Assert.True(SunFrom(89, 0, 0).Y < -0.3 && SunFrom(89, 0, 182 * Day).Y > 0.3);
    }

    [Fact]
    public void TheMoonKeepsOneFaceToTheEarth()
    {
        int earth = Sol.IndexOf("Earth"), moon = Sol.IndexOf("Moon");
        for (double day = 0; day < 60; day += 3)
        {
            double time = day * Day;
            var face = Vector3D.Transform(Vector3D<double>.UnitX, Sol.Turned(moon, time));
            var toward = Vector3D.Normalize(Sol.At(earth, time).Position - Sol.At(moon, time).Position);
            Assert.True(Vector3D.Dot(face, toward) > 0.98, $"day {day}: {Vector3D.Dot(face, toward)}");
        }
    }

    [Fact]
    public void PlacesAreCountedFromTheirPlanetAndPlanetsFromTheSun()
    {
        double time = 12345.6;
        int earth = Sol.IndexOf("Earth"), moon = Sol.IndexOf("Moon"), mars = Sol.IndexOf("Mars"), neptune = Sol.IndexOf("Neptune");
        // However a body is reached, it is in the same place.
        foreach (var (a, b) in new[] { (earth, moon), (moon, earth), (moon, mars), (0, neptune), (neptune, moon), (mars, mars) })
            Assert.InRange((Sol.Between(a, b, time) - (Sol.At(b, time).Position - Sol.At(a, time).Position)).Length, 0, 0.01);

        // Neptune is too far from the sun to count a millimetre from there. Two people on it are still that far apart.
        var here = Sol.PlaceOn(neptune, 10, 20, 0, V(1, 0, 2));
        var there = Sol.PlaceOn(neptune, 10, 20, 0, V(1.001, 0, 2));
        Assert.Equal(1e-3, Sol.Between(here, there, time).Length, 1e-7);

        // A station over Rome is as high as it says, and its distance to the moon is that from Earth, give or take a planet.
        var station = Sol.PlaceOn(earth, 41.9, 12.5, 400_000, default);
        Assert.Equal(6_771_000, station.At.Length, 1e-3);
        var crater = Sol.PlaceOn(moon, 0, 0, 0, default);
        Assert.InRange(Sol.Between(station, crater, time).Length - Sol.Between(earth, moon, time).Length, -9e6, 9e6);
        Assert.InRange(Sol.FromSun(station, time).Length, 1.45e11, 1.53e11);
        // From there to the moon is as far as it looks when both are counted from the sun.
        Assert.InRange((Sol.Between(station, crater, time) - (Sol.FromSun(crater, time) - Sol.FromSun(station, time))).Length, 0, 0.01);
    }
}
