using System.Numerics;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Where two hit shapes touch.</summary>
public sealed class ColliderTouchTests
{
    private const float Gap = 0.03f, Apart = 0.07f;

    private static readonly BoneColliderDefinition Arm = new() { Shape = ColliderShapeKind.Capsule, Radius = 0.05f, Length = 0.4f };
    private static readonly BoneColliderDefinition Chest = new() { Shape = ColliderShapeKind.Box, Size = new Vector3(0.4f, 0.5f, 0.2f) };

    private static List<(Vector3D<double> At, float Gap)> Touch(BoneColliderDefinition a, Vector3D<double> atA, Quaternion turnA, BoneColliderDefinition b, Vector3D<double> atB)
    {
        var into = new List<(Vector3D<double>, float)>();
        ColliderTouch.Collect(a, new ColliderPose(atA, turnA), b, new ColliderPose(atB, Quaternion.Identity), Gap, Apart, into);
        return into;
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e7)]
    public void TheEndOfAnArmTouchesAChest(double far)
    {
        // It points at the front of the chest, and its tip is 1 cm off.
        var chest = new Vector3D<double>(far, 1, 0);
        var places = Touch(Arm, chest + new Vector3D<double>(0, 0.1, 0.1 + 0.01 + 0.05 + 0.2), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f), Chest, chest);
        var place = Assert.Single(places);
        Assert.Equal(0.01f, place.Gap, 3);
        Assert.True((place.At - chest - new Vector3D<double>(0, 0.1, 0.105)).Length < 1e-3, $"{place.At - chest}");
    }

    [Fact]
    public void AnArmThatLiesOnAChestTouchesAlongIt()
    {
        var places = Touch(Arm, new Vector3D<double>(0, 0, 0.15), Quaternion.Identity, Chest, default);
        Assert.Equal(3, places.Count);
        Assert.All(places, p => Assert.Equal(0f, p.Gap, 3));
    }

    [Fact]
    public void ApartNothingTouches() => Assert.Empty(Touch(Arm, new Vector3D<double>(0, 0, 0.19), Quaternion.Identity, Chest, default));

    [Fact]
    public void OneInsideTheOtherTouches() => Assert.NotEmpty(Touch(Arm, default, Quaternion.Identity, Chest, default));
}
