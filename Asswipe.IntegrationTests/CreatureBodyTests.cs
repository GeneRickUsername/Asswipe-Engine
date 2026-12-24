using System.Numerics;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;
using Xunit;
using Xunit.Abstractions;

namespace Asswipe.IntegrationTests;

/// <summary>What a joined creature gets from its parts besides the skin: hit shapes, layers, organs.</summary>
[Collection("Game")]
public sealed class CreatureBodyTests(ITestOutputHelper output)
{
    private static (MeshData Mesh, CreatureBody Body) Make(CreaturePrototype? creature = null, Func<string, CreaturePartPrototype?>? partOf = null)
    {
        var protos = CreatureMeshTests.Loaded.Value;
        var mesh = CreatureMesh.Build(creature ?? protos.Index<CreaturePrototype>("ClayGrub"), protos, _ => throw new InvalidOperationException(), out var sources);
        return (mesh, CreatureBody.Of("test", mesh, sources, partOf ?? (id => protos.TryIndex<CreaturePartPrototype>(id))));
    }

    private static ColliderPose Pose(MeshData mesh, BoneColliderDefinition shape)
    {
        Matrix4x4.Invert(mesh.Skeleton!.BoneInfo[shape.Bone].InvBindPose, out var bone);
        return BoneColliderMath.GetWorldPose(bone.Translation.ToDouble(), Turn(bone), shape);
    }

    private static Quaternion Turn(Matrix4x4 bone) => Matrix4x4.Decompose(bone, out _, out var turn, out _) ? turn : Quaternion.Identity;

    [Theory]
    [InlineData(1f)]
    [InlineData(1.6f)]
    public void TheHitShapesFollowTheSkin(float size)
    {
        var grub = CreatureMeshTests.Loaded.Value.Index<CreaturePrototype>("ClayGrub");
        var joint = Asswipe.Shared.Systems.Body.CreatureAuthoring.Clone(grub.Parts[0]);
        joint.Scale = size;
        var (mesh, body) = Make(new CreaturePrototype { ID = "x", Body = grub.Body, Parts = [joint] });
        Assert.Equal(mesh.Skeleton!.BoneNames.Order(), body.Profile.Bodies.Select(b => b.Bone).Order());
        var poses = body.Profile.Bodies.Select(b => (Shape: b, Pose: Pose(mesh, b))).ToList();
        // How far the skin is from the nearest shape: grown or shrunk until it touches.
        var off = mesh.Vertices.Select(v => poses.Min(p => MathF.Abs(OutOf(p.Shape, p.Pose, v.Position)))).Order().ToArray();
        output.WriteLine($"middle {off[off.Length / 2] * 100:0.0} cm, 90% within {off[off.Length * 9 / 10] * 100:0.0} cm, most {off[^1] * 100:0.0} cm");
        Assert.True(off[off.Length / 2] < 0.01f && off[off.Length * 9 / 10] < 0.03f && off[^1] < 0.08f);

        static float OutOf(BoneColliderDefinition shape, ColliderPose pose, Vector3 p)
        {
            var near = Vector3.Transform((p.ToDouble() - pose.Center).ToFloat(), Quaternion.Inverse(pose.Rotation));
            return Vector3.Distance(near, new Vector3(0, Math.Clamp(near.Y, -shape.Length / 2, shape.Length / 2), 0)) - shape.Radius;
        }
    }

    [Fact]
    public void BonesAreWhatTheirNamesSay()
    {
        var profile = Make().Body.Profile;
        Assert.Equal(HitZone.Head, profile.Find("head")!.Zone);
        Assert.Equal(HitZone.UpperArm, profile.Find("upper_arm.R")!.Zone);
        Assert.Equal(RagdollJointKind.Hinge, profile.Find("forearm.L")!.Joint.Kind);
        Assert.Equal(RagdollJointKind.None, profile.Find("hips")!.Joint.Kind);
        Assert.Equal(1f, profile.Bodies.Sum(b => b.MassFraction), 3);
        Assert.InRange(profile.TotalMass, 80f, 250f);
    }

    [Fact]
    public void BothSidesAreAlike()
    {
        var (mesh, body) = Make();
        foreach (var left in body.Profile.Bodies.Where(b => b.Bone.EndsWith(".L")))
        {
            var right = body.Profile.Find(CreatureMesh.OtherSide(left.Bone))!;
            Assert.Equal(left.Radius, right.Radius, 2);
            var (a, b) = (Pose(mesh, left).Center, Pose(mesh, right).Center);
            Assert.True((new Vector3D<double>(-a.X, a.Y, a.Z) - b).Length < 0.01, left.Bone);
        }
    }

    [Fact]
    public void ASecondPairOfArmsHasItsOwnLayersAndOrgans()
    {
        var protos = CreatureMeshTests.Loaded.Value;
        var grub = protos.Index<CreaturePrototype>("ClayGrub");
        var arm = protos.Index<CreaturePartPrototype>("ClayArm");
        var own = new CreaturePartPrototype
        {
            ID = arm.ID, Bones = arm.Bones,
            Organs = [new() { Id = "GlandL", Bone = "forearm.L", Offset = new(0.01f, 0.1f, 0), HalfExtents = new(0.02f) }],
        };
        var low = new CreatureJoint { Part = "ClayArm", Bone = "hips", Offset = new(0.05f, 0.05f, 0), Rotation = grub.Parts[0].Rotation, Scale = 1.5f, Blend = 0.04f, Mirror = true };
        var body = Make(new CreaturePrototype { ID = "x", Body = grub.Body, Parts = [grub.Parts[0], low] }, id => id == arm.ID ? own : protos.TryIndex<CreaturePartPrototype>(id)).Body;
        Assert.Equal("HumanForearm", body.Layers["forearm"].Id);
        Assert.Equal("HumanForearm", body.Layers["forearm_2"].Id);
        Assert.Equal("HumanChest", body.Layers["chest"].Id);
        Assert.Equal(HitZone.LowerArm, body.Profile.Find("forearm_2.R")!.Zone);
        Assert.Equal(["Brain", "GlandL", "GlandL2", "GlandR", "GlandR2", "Heart"], body.Organs.Select(o => o.Id).Order());
        var big = body.Organs.Find(o => o.Id == "GlandR2")!;
        Assert.Equal("forearm_2.R", big.Bone);
        Assert.True(Vector3.Distance(big.Offset, new(-0.015f, 0.15f, 0)) < 1e-4f && MathF.Abs(big.HalfExtents.X - 0.03f) < 1e-4f);
    }
}
