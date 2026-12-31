using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Shared.Data.Atmosphere;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Wind through openings: which way, how strong, and when it stops.</summary>
public sealed class WindTests
{
    /// <summary>A mouth of 3 m, with the air at a tenth of its real speed: the numbers of the design doc.</summary>
    [Theory, InlineData(5f, 7.2f), InlineData(10f, 1.8f), InlineData(20f, 0.45f), InlineData(2f, 20f)]
    public void AMouthDrawsAirInFromAllAround(float distance, float speed)
    {
        var mouth = new WindSource { Area = MathF.Tau * 9f, Speed = 20f, Density = 1.2f };
        Assert.True(Vector3.Distance(mouth.WindAt(new Vector3D<double>(distance, 0, 0)), new Vector3(-speed, 0, 0)) < 0.02f);
        mouth.Speed = -20f;
        Assert.True(Vector3.Distance(mouth.WindAt(new Vector3D<double>(0, 0, distance)), new Vector3(0, 0, speed)) < 0.02f);
    }

    [Fact]
    public void AHoleDrawsOnOneSideAndBlowsOnTheOther()
    {
        var hole = new WindSource { Way = Vector3.UnitX, Area = 1f, Speed = 20f, Density = 1.2f };
        Assert.True(Vector3.Distance(hole.WindAt(new Vector3D<double>(-0.01f, 0, 0)), Vector3.UnitX * 20f) < 0.1f);
        Assert.True(hole.WindAt(new Vector3D<double>(-1, 2, 0)) is { X: > 0, Y: < 0 }); // toward it
        Assert.True(hole.WindAt(new Vector3D<double>(1, 2, 0)) is { X: > 0, Y: > 0 }); // away from it
    }

    /// <summary>The design doc: 43 N on a person at 10 m/s, and 170 N at 20 m/s.</summary>
    [Fact]
    public void ThePushIsWhatItReallyIs()
    {
        WindField Field(float speed) => new([new WindSource { Way = Vector3.UnitX, Area = 1000f, Speed = speed, Density = 1.225f }], 0.7f / 80f, 0.3f);
        Assert.InRange(Field(10f).PushAt(Vector3D<double>.Zero, Vector3.Zero).X * 80f, 42f, 44f);
        Assert.InRange(Field(20f).PushAt(Vector3D<double>.Zero, Vector3.Zero).X * 80f, 168f, 175f);
        Assert.Equal(Vector3.Zero, Field(10f).PushAt(Vector3D<double>.Zero, Vector3.UnitX * 10f)); // carried along
        Assert.Equal(Vector3.Zero, Field(0.2f).PushAt(Vector3D<double>.Zero, Vector3.Zero));
        Assert.Equal(Vector3.Zero, WindField.Still.PushAt(Vector3D<double>.Zero, Vector3.UnitX));
    }
}
