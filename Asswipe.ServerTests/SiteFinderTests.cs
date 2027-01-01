using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Ground;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>What the Map Editor says of ground to build on, and the sites it finds.</summary>
public sealed class SiteFinderTests
{
    private static PlanetGround Ground() => new(radius: 10000.0, relief: 400f, seaLevel: 0.25f, plates: 8, cells: 32, seed: 4242, rules: new GroundRulesPrototype());

    [Fact]
    public void SitesAreDryFlatAndApart()
    {
        var ground = Ground();
        var wish = new SiteWish(50.0, 12.0);
        var found = SiteFinder.Find(ground, wish, 800, 6, 1000.0);
        Assert.NotEmpty(found);
        foreach (var (way, _) in found) Assert.Null(GroundSite.Of(ground, way, 25.0).Wrong(wish.Steepest));
        for (int i = 0; i < found.Count; i++)
            for (int k = 0; k < i; k++)
                Assert.True((found[i].Way - found[k].Way).Length * ground.Radius > 990.0);
    }

    [Fact]
    public void ACoastHasWaterNearIt()
    {
        var ground = Ground();
        foreach (var (way, _) in SiteFinder.Find(ground, new(25.0, 20.0, 400.0), 1500, 4, 500.0))
            Assert.True(SiteFinder.Coastal(ground, way, 400.0));
    }

    [Fact]
    public void WhatIsWrongIsSaid()
    {
        Assert.Equal("too steep: 31 deg", new GroundSite(31.0, -5.0).Wrong(20.0));
        Assert.Equal("12 m under water", new GroundSite(31.0, 12.0).Wrong(20.0));
        Assert.Null(new GroundSite(5.0, double.NegativeInfinity).Wrong(20.0));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    public void APlaceBesideIsAsFarAndThatWay(double bearing)
    {
        var way = SettlementPlacement.Direction(30.0, 40.0);
        var beside = GroundSite.Beside(way, 0.01, bearing);
        Assert.Equal(0.01, Math.Acos(Vector3D.Dot(way, beside)), 6);
        Assert.True(Asswipe.Shared.Data.Space.SolarSystem.Coordinates(beside).Latitude > 30.0);
    }

    [Fact]
    public void OnePointOfARoadMovesAlone()
    {
        var town = new SettlementComponent { On = "Home", Nodes = [new() { Id = 1, Latitude = 1 }, new() { Id = 2, Latitude = 2 }] };
        SettlementPlacement.MoveNode(ref town, 2, SettlementPlacement.Direction(5.0, 6.0));
        Assert.Equal(1.0, town.Nodes[0].Latitude);
        Assert.Equal(5.0, town.Nodes[1].Latitude, 6);
        Assert.Equal(6.0, town.Nodes[1].Longitude, 6);
    }
}
