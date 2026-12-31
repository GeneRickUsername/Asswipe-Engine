using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Space;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What of a satellite can be worked out on paper.</summary>
public sealed class StampPathTests
{
    private const double Mu = 8.829e7;

    [Theory]
    [InlineData(166.1, 0, 3200, 3200)] // round
    [InlineData(200, 0, 3200, 8445)] // stretched
    [InlineData(300, 0, 3200, double.PositiveInfinity)] // leaves
    public void AnOrbitKnowsHowLowAndHighItGoes(double along, double up, double low, double high)
    {
        var (l, h) = new Orbit(new Vector3D<double>(0, 3200, 0), new Vector3D<double>(along, up, 0), Mu, 0).Range;
        Assert.InRange(l, low - 5, low + 5);
        if (double.IsInfinity(high)) Assert.Equal(high, h); else Assert.InRange(h, high * 0.99, high * 1.01);
    }

    [Fact]
    public void NoSpaceOpensInAPlanet()
    {
        var map = new SpaceMap(8000);
        var middle = new Vector3D<double>(0, -3000, 0);
        map.Hold(0, middle, 4000);
        for (int i = 0; i < 20; i++) map.Add(map.Free());
        foreach (int slot in map.Open.Where(s => s != 0)) Assert.True((map.Middle(slot) - middle).Length > 7999);
        Assert.Equal(0, map.SlotAt(middle * 2.3));
        map.LetGo();
        Assert.Contains(map.Free(), Enumerable.Range(1, 20));
    }
}

/// <summary>Runs the stamps scenario once for all its tests.</summary>
public sealed class StampRun
{
    public readonly ScenarioRun Run = new("stamps", ScenarioRun.Timeout(8));
}

/// <summary>Levels stamped into the Solar map, in the real game.</summary>
public sealed class StampTests(StampRun fixture) : IClassFixture<StampRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void OnlyWhatIsNearLoads() { _run.Assert("load"); _run.Assert("asleep"); }

    [Fact] public void ALockedLevelBecomesPartOfThePlanet() { _run.Assert("locked"); _run.Assert("ship"); _run.Assert("go.arena"); }

    [Fact] public void AMovingOneGoesRoundThePlanet() { _run.Assert("orbit.loads"); _run.Assert("orbit"); _run.Assert("orbit.floats"); }

    [Fact] public void AMoonOpensWhenSomeoneNeedsIt() { _run.Assert("moon.opens"); _run.Assert("moon"); _run.Assert("spin"); }

    [Fact] public void StampsAreMadeAndRemoved() { _run.Assert("make"); _run.Assert("falls"); _run.Assert("itself"); _run.Assert("remove"); _run.Assert("occupied"); }

    [Fact] public void TheMenuDoesTheSame() { _run.Assert("menu.places"); _run.Assert("menu.stamps"); }

    [Fact] public void LeavingCleansEverything() => _run.Assert("reload");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>The one sun, planet and moon that Sky Test lies among.</summary>
public sealed class SimpleSystemTests
{
    [Fact]
    public void TheSunIsUpAtBothMouthsAtFirst()
    {
        var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Space"));
        var system = new SolarSystem(protos.Index<SolarSystemPrototype>("Simple"));
        Assert.Equal(3, system.Bodies.Count);
        int planet = system.IndexOf("Planet");
        // Up at the far mouth, from the middle of the planet (Assets/Maps/Sky.yml).
        var far = Vector3D.Normalize(new Vector3D<double>(2964.632, -2323.647 + 3055, -160.234));
        for (double time = 0; time <= 600; time += 60)
        {
            var toMap = Quaternion<double>.Conjugate(system.Standing(planet, 140, -90, time));
            var sun = Vector3D.Normalize(Vector3D.Transform(-system.At(planet, time).Position, toMap));
            Assert.True(sun.Y > 0.05 && Vector3D.Dot(sun, far) > 0.3, $"{time} s: {sun.Y:0.00} here, {Vector3D.Dot(sun, far):0.00} there");
        }
    }
}

/// <summary>Where on a body something is, there and back.</summary>
public sealed class CoordinateTests
{
    [Theory]
    [InlineData(-30, -90)]
    [InlineData(12.5, 170)]
    [InlineData(80, -3)]
    public void ComeBackFromADirection(double latitude, double longitude)
    {
        var way = Vector3D.Transform(Vector3D<double>.UnitY, SolarSystem.Level(latitude, longitude));
        var (lat, lon) = SolarSystem.Coordinates(way);
        Assert.Equal(latitude, lat, 6);
        Assert.Equal(longitude, lon, 6);
    }
}

/// <summary>Runs the map editor scenario once for all its tests.</summary>
public sealed class MapEditorRun
{
    public readonly ScenarioRun Run = new("map-editor", ScenarioRun.Timeout(8));
}

/// <summary>Editing the Solar map as the admin ghost.</summary>
public sealed class MapEditorTests(MapEditorRun fixture) : IClassFixture<MapEditorRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void OnlyWhatChangedIsSpawnedAgain() { _run.Assert("open"); _run.Assert("stamps.load"); _run.Assert("patch"); }

    [Fact] public void AStampIsOneObject() { _run.Assert("stamp.move"); _run.Assert("stamp.drag"); _run.Assert("stamp.put"); _run.Assert("stamp.delete"); }

    [Fact] public void OneGoesIntoAStampAndOut() { _run.Assert("into"); _run.Assert("system"); }

    [Fact] public void WhatTheHandsHoldIsNotSaved() { _run.Assert("hands.off"); _run.Assert("hands.take"); _run.Assert("reload"); }

    [Fact] public void WhatIsPutDownIsBackInTheMap() { _run.Assert("hands.put"); _run.Assert("close"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}
