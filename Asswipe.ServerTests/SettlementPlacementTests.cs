using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Maps;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>A settlement moves and turns as one piece, on a planet and on a flat map.</summary>
public sealed class SettlementPlacementTests
{
    private static SettlementComponent Town(string on) => new()
    {
        On = on,
        Nodes =
        [
            new() { Id = 1, Latitude = 10.00, Longitude = 179.99, X = 0, Z = 0 },
            new() { Id = 2, Latitude = 10.00, Longitude = -179.97, X = 40, Z = 0 },
            new() { Id = 3, Latitude = 10.04, Longitude = 179.99, X = 0, Z = -40 },
        ],
    };

    private static double Apart(SettlementNode a, SettlementNode b) =>
        (SettlementPlacement.Direction(a.Latitude, a.Longitude) - SettlementPlacement.Direction(b.Latitude, b.Longitude)).Length;

    [Theory]
    [InlineData(-45.0, 20.0)]
    [InlineData(80.0, -120.0)]
    [InlineData(0.0, 180.0)]
    public void ATownOnAPlanetKeepsItsShapeAndItsNorth(double latitude, double longitude)
    {
        var (town, before) = (Town("Home"), Town("Home"));
        Assert.True(SettlementPlacement.MoveTo(ref town, SettlementPlacement.Direction(latitude, longitude)));
        Assert.True(SettlementPlacement.TryMiddle(town, out var middle));
        Assert.True((middle - SettlementPlacement.Direction(latitude, longitude)).Length < 1e-8);
        for (int i = 0; i < 3; i++)
            Assert.Equal(Apart(before.Nodes[i], before.Nodes[(i + 1) % 3]), Apart(town.Nodes[i], town.Nodes[(i + 1) % 3]), 7);
        Assert.True(town.Nodes[2].Latitude > town.Nodes[0].Latitude);
        Assert.Equal([1, 2, 3], town.Nodes.Select(n => n.Id));
    }

    [Fact]
    public void FourQuarterTurnsBringATownBack()
    {
        var (town, before) = (Town("Home"), Town("Home"));
        for (int i = 0; i < 4; i++) SettlementPlacement.Turn(ref town, 90.0);
        for (int i = 0; i < 3; i++) Assert.True(Apart(before.Nodes[i], town.Nodes[i]) < 1e-7);
    }

    [Fact]
    public void AFlatTownSlidesAndTurnsTheWayOtherThingsDo()
    {
        var town = Town("");
        SettlementPlacement.MoveTo(ref town, 100.0, 50.0);
        var (x, z) = SettlementPlacement.FlatMiddle(town);
        Assert.Equal(100.0, x, 1);
        Assert.Equal(50.0, z, 1);
        Assert.Equal(40f, town.Nodes[1].X - town.Nodes[0].X, 2);
        // Counter-clockwise from above, +X turns to -Z.
        SettlementPlacement.Turn(ref town, 90.0);
        Assert.Equal(0f, town.Nodes[1].X - town.Nodes[0].X, 1);
        Assert.Equal(-40f, town.Nodes[1].Z - town.Nodes[0].Z, 1);
    }

    [Fact]
    public void ATownWithoutRoadsHasNoMiddle()
    {
        var town = new SettlementComponent { On = "Home" };
        Assert.False(SettlementPlacement.TryMiddle(town, out _));
        Assert.False(SettlementPlacement.MoveTo(ref town, Vector3D<double>.UnitY));
    }
}
