using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

public class PatchPlaceTests
{
    // The middle of the world, the lattice of spaces, high over a planet, and on the far side of one.
    public static TheoryData<double, double, double> Places => new() { { 0.3, 1.7, -4.2 }, { 8000.123, 40.5, -7999.75 }, { 12.1, 90000.37, 3.3 }, { -6371000.41, 128.0, 6371000.077 } };

    [Theory]
    [MemberData(nameof(Places))]
    public void APlaceIsAsFineEverywhere(double x, double y, double z)
    {
        var at = new Vector3D<double>(x, y, z);
        var place = PatchPlace.Of(at);
        Assert.True((place.World - at).Length < 2e-5, $"{(place.World - at).Length} m off");
        Assert.True(MathF.Abs(place.Offset.X) <= 128f && MathF.Abs(place.Offset.Y) <= 128f && MathF.Abs(place.Offset.Z) <= 128f);
        // Reading a place and writing it back doesn't move it.
        Assert.Equal(place.World, PatchPlace.Of(place.World).World);
        // Nor does it matter whether two places share a patch.
        var step = new Vector3(200f, 0.25f, -0.001f);
        Assert.True((PatchPlace.Of(at + step.ToDouble()).From(place) - step).Length() < 5e-5f);
    }

    [Fact]
    public void ATransformHoldsAWorldMatrixFarOut()
    {
        var t = new TransformComponent { Position = new Vector3D<double>(6371000.077, 300.2, -5.5), Rotation = Quaternion.Normalize(new Quaternion(0.2f, 0.5f, -0.1f, 0.8f)), Scale = new Vector3(2f, 1f, 0.5f) };
        var exact = t.LocalMatrix;
        t.WorldMatrix = exact;
        foreach (var p in new[] { Vector3D<double>.Zero, new Vector3D<double>(1, 2, -3) })
            Assert.True((Vector3D.Transform(p, t.WorldMatrix) - Vector3D.Transform(p, exact)).Length < 3e-5);
        Assert.Equal(Matrix4X4<double>.Identity, new TransformComponent().WorldMatrix);
    }

    [Fact]
    public void FilesAndEditorsSeePositionsInTheWorld()
    {
        var members = ComponentMember.Of(typeof(TransformComponent));
        Assert.Equal(["Position", "Rotation", "Scale", "WorldMatrix"], members.Select(m => m.Name).Order());
        object t = new TransformComponent();
        members.First(m => m.Name == "Position").SetValue(t, new Vector3D<double>(1000.5, 2, 3));
        Assert.Equal(new Vector3D<double>(1000.5, 2, 3), ((TransformComponent)t).Position);
    }

    [Fact]
    public void OnlyFloatsAndWholeNumbersAreKept()
    {
        static IEnumerable<Type> Kept(Type type) => type.IsPrimitive ? [type]
            : type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SelectMany(f => Kept(f.FieldType));
        Assert.DoesNotContain(typeof(double), Kept(typeof(TransformComponent)));
    }
}
