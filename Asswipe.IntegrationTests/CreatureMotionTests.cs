using System.Numerics;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.IK;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>How a creature stands, walks and strikes, from the parts it is made of.</summary>
[Collection("Game")]
public sealed class CreatureMotionTests
{
    private static (MeshData Mesh, CreatureMotion Motion, Dictionary<int, string> Problems) Make(string id, int pairs = 99)
    {
        var protos = CreatureMeshTests.Loaded.Value;
        var creature = CreatureAuthoring.Clone(protos.Index<CreaturePrototype>(id), id);
        creature.Parts = creature.Parts.Take(pairs).ToList();
        var problems = new Dictionary<int, string>();
        var mesh = CreatureMesh.Build(creature, (part, shape) => CreatureMesh.PartOf(part, shape, protos, _ => throw new InvalidOperationException()), out var sources, problems);
        return (mesh, CreatureMotion.Of(mesh, sources, p => protos.TryIndex<CreaturePartPrototype>(p)), problems);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ItWalksOnAnyNumberOfLegs(int pairs)
    {
        var (mesh, motion, problems) = Make("ClayCrawler", pairs);
        Assert.Empty(problems);
        Assert.Equal(pairs * 2, motion.Legs.Count);
        // Half of them stand while the others step, and the two of a pair take turns.
        Assert.Equal(pairs, motion.Legs.Count(l => l.PhaseOffset == 0f));
        foreach (var leg in motion.Legs.Where(l => l.Role == GaitLimbRole.LeftFoot))
            Assert.NotEqual(leg.PhaseOffset, motion.Legs.Single(l => l.EndEffectorBone == CreatureMesh.OtherSide(leg.EndEffectorBone)).PhaseOffset);
        Assert.All(motion.Legs, l => Assert.True(l.RestLocalOffset.Y is > 0.02f and < 0.12f && l.StrideLength > 0.2f && l.StrideHeight > 0.05f));
        // The lowest sole is a little under the ground, so the knees are bent.
        var lifted = CreatureMotion.Lifted(mesh, motion.Lift);
        Assert.InRange(lifted.Vertices.Min(v => v.Position.Y), -0.08f, -0.02f);
    }

    [Fact]
    public void LiftingMovesTheBonesAlong()
    {
        var (mesh, _, _) = Make("ClayCrawler");
        var lifted = CreatureMotion.Lifted(mesh, 0.5f);
        foreach (string bone in mesh.Skeleton!.BoneNames)
        {
            Matrix4x4.Invert(mesh.Skeleton.BoneInfo[bone].InvBindPose, out var was);
            Matrix4x4.Invert(lifted.Skeleton!.BoneInfo[bone].InvBindPose, out var now);
            Assert.True(Vector3.Distance(was.Translation + new Vector3(0, 0.5f, 0), now.Translation) < 1e-4f, bone);
        }
    }

    [Fact]
    public void OnlyWhatHasLegsWalksAndOnlyWhatHasABlowStrikes()
    {
        var (_, grub, _) = Make("ClayGrub");
        Assert.True(grub.Legs.Count == 0 && grub.Blows.Count == 0 && grub.Lift == 0f);
        var blow = Assert.Single(Make("ClayCrawler").Motion.Blows);
        Assert.True(blow.Bone == "head" && blow.From == "chest" && blow.Reach > 0.5f);
    }

    [Fact]
    public void ABlowDrawsBackHitsAndComesHome()
    {
        var blow = new CreatureBlow("head", "neck", 0.5f, new PartBlow { Windup = 0.4f, Out = 0.1f, Back = 0.3f, DrawBack = 0.4f });
        Vector3 rest = new(0, 1, 0.5f), from = new(0, 1, 0.2f), aim = new(0, 1, 2f);
        Vector3 At(float t) => CreatureBlowSystem.PathAt(blow, t, rest, from, aim);
        Assert.Equal(rest, At(0f));
        Assert.True(Vector3.Distance(At(0.4f), new Vector3(0, 1, 0.3f)) < 1e-4f);
        // No farther than it can reach.
        Assert.True(Vector3.Distance(At(0.5f), new Vector3(0, 1, 0.7f)) < 1e-4f);
        Assert.True(Vector3.Distance(At(0.8f), rest) < 1e-4f);
    }

    [Fact]
    public void AFootStaysInItsPlaceWhileTheBodyTurns()
    {
        // The body goes forward and turns; a planted foot goes back under it as fast as the ground does there.
        const float speed = 1.5f, stride = 0.6f, dt = 0.001f;
        Vector3 rate = new(0, 0.8f, 0), rest = new(0.4f, 0, 0.5f);
        float at = 0.05f, next = at - speed * dt;
        Vector3 Foot(float along) => rest + Vector3.UnitZ * along + ProceduralAnimationSystem.TurnStep(rate, rest, along, speed, stride);
        var moved = (Foot(next) - Foot(at)) / dt;
        Assert.True(Vector3.Distance(moved, -(Vector3.UnitZ * speed + Vector3.Cross(rate, rest))) < 1e-2f);
        // A quick turn on the spot doesn't throw the legs out.
        Assert.True(ProceduralAnimationSystem.TurnStep(rate * 20f, rest, 0.3f, 0f, stride).Length() <= stride * 0.5f + 1e-4f);
    }
}
