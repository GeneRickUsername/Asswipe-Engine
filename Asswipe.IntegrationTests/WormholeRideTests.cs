using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Data.Wormholes;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>How a car goes through a wormhole: all at once, level, and without a jump for the points of it that were past the mouth before.</summary>
public sealed class WormholeRideTests
{
    private static Quaternion Around(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180f);

    private static Wormhole Hole(double length, double raise = 0.0) => new(new WormholeEnd(new(0, raise, 0), Around(Vector3.UnitY, 30f)),
        new WormholeEnd(new Vector3D<double>(8000, 20 + raise, -16000), Around(Vector3.UnitY, -110f)), 3.0, length, new Vector3D<double>(-16000, 0, 8000), Raise: raise);

    private static void Same(in Vector3D<double> expected, in Vector3D<double> actual, double within = 1e-3) => Assert.True((expected - actual).Length < within, $"{actual} instead of {expected}");
    private static Vector3D<double> Turned(in SpacePose way, in Vector3D<double> v) => Vector3D.Transform(v, way.Turn);

    [Theory]
    [InlineData(6.0, 0.0), InlineData(6.0, 1.2), InlineData(0.0, 0.0)]
    public void ItStaysLevelAndAsHighOverTheFloor(double length, double raise)
    {
        var hole = Hole(length, raise);
        const double wide = 3.0; // the ball counts as wide on the floor as it is in its middle
        foreach (double angle in new[] { 0.0, 1.0, 2.5, 4.0 })
        {
            var toward = new Vector3D<double>(Math.Sin(angle), 0, Math.Cos(angle));
            Assert.False(WormholeRide.Next(hole, toward * (wide + 0.01) + new Vector3D<double>(0, 0.3, 0)).HasValue);
            var foot = toward * (wide - 0.05) + new Vector3D<double>(0, 0.3, 0);
            var way = WormholeRide.Next(hole, foot);
            Assert.True(way.HasValue);
            Same(Vector3D<double>.UnitY, Turned(way.Value, Vector3D<double>.UnitY));
            Assert.Equal(length > 0.0 ? 0.3 : 20.3, way.Value.Of(foot).Y, 1e-3);
            if (length <= 0.0) continue;
            // It drives on inward, and doesn't go back at once.
            var there = way.Value.Of(foot);
            var place = WormholeThroat.At(hole, there);
            Assert.InRange(place.Depth, 0.0, 0.2);
            var onward = there + Turned(way.Value, -toward);
            Assert.Equal(place.Depth + 1.0, WormholeThroat.At(hole, onward).Depth, 1e-3);
            Assert.False(WormholeRide.Next(hole, there).HasValue);
            Assert.False(WormholeRide.Next(hole.Back, there).HasValue);
        }
    }

    [Fact]
    public void ItComesOutOfTheOtherEndGoingAway()
    {
        var hole = Hole(6.0);
        var foot = WormholeThroat.PointAt(hole, new ThroatPlace(2.0, 0.3, 6.05));
        Assert.False(WormholeRide.Next(hole, foot).HasValue);
        var way = WormholeRide.Next(hole.Back, foot);
        Assert.True(way.HasValue);
        var there = way.Value.Of(foot);
        Assert.Equal(20.3, there.Y, 1e-3);
        var off = there with { Y = 20 } - hole.Far.Center;
        Assert.InRange(off.Length, 3.0, 3.1);
        var deeper = WormholeThroat.PointAt(hole, new ThroatPlace(2.0, 0.3, 7.05)) - foot;
        Same(off / off.Length, Turned(way.Value, deeper));
        Assert.False(WormholeRide.Next(hole, there).HasValue || WormholeRide.Next(hole.Back, there).HasValue);
    }

    /// <summary>What a wheel stands on before its car is through is what it stands on right after.</summary>
    [Fact]
    public void WhatIsPastTheMouthIsAlreadyOnTheOtherSide()
    {
        var hole = Hole(6.0);
        Vector3D<double> before = new(0, 0.3, 3.001), after = new(0, 0.3, 2.999), front = new(0.8, 0.5, -1.5), rear = new(0.8, 0.5, 1.5);
        Assert.False(WormholeRide.Next(hole, before).HasValue);
        Assert.False(WormholeRide.Ahead(hole, before, before + rear).HasValue);
        var ahead = WormholeRide.Ahead(hole, before, before + front);
        var through = WormholeRide.Next(hole, after);
        Assert.True(ahead.HasValue);
        Assert.True(through.HasValue);
        Same(through.Value.Of(after + front), ahead.Value.Of(before + front), 0.01);

        // From inside, its rear is still out there.
        var foot = through.Value.Of(after);
        var back = WormholeRide.Ahead(hole, foot, through.Value.Of(after + rear));
        Assert.True(back.HasValue);
        Same(after + rear, back.Value.Of(through.Value.Of(after + rear)), 0.01);
    }

    [Fact]
    public void AClosingThroatPutsItOutside()
    {
        var hole = Hole(6.0);
        var foot = WormholeThroat.PointAt(hole, new ThroatPlace(-1.0, 0.3, 2.0));
        var there = WormholeRide.Out(hole, foot, 0.5).Of(foot);
        Assert.Equal(3.5, (there with { Y = 0 }).Length, 1e-3);
        Assert.Equal(0.3, there.Y, 1e-3);
    }
}
