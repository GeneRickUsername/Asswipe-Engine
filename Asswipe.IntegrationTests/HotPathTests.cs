using System.Numerics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the crowd scenario once for all the crowd tests.</summary>
public sealed class CrowdRun
{
    public readonly ScenarioRun Run = new("crowd", ScenarioRun.Timeout(5));
}

/// <summary>A big fight on a planet. What each system costs in it is in the run's output.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class CrowdTests(CrowdRun fixture) : IClassFixture<CrowdRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void TheDeadSleepAndAreNotPosed() { _run.Assert("planet"); _run.Assert("dead.sleep"); _run.Assert("dead.left-alone"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, r.Detail);
}

/// <summary>The quick ways skeletons go give what the plain ways gave.</summary>
public sealed class HotPathTests
{
    [Fact]
    public void BoneMatricesAreTheSameToTheLastBit()
    {
        var random = new Random(5);
        float Any(float most) => (random.NextSingle() * 2f - 1f) * most;
        var world = Matrix4X4<double>.Identity;
        for (int i = 0; i < 2000; i++)
        {
            var bone = new TransformComponent
            {
                Position = new Vector3D<double>(Any(4000f), Any(1f), Any(9f)),
                Rotation = Quaternion.Normalize(new Quaternion(Any(1f), Any(1f), Any(1f), Any(1f))),
                Scale = new Vector3(1f + Any(0.5f), 1f + Any(0.5f), 1f + Any(0.5f)),
            };
            var plain = Matrix4X4.CreateScale(new Vector3D<double>(bone.Scale.X, bone.Scale.Y, bone.Scale.Z))
                * Matrix4X4.CreateFromQuaternion(new Quaternion<double>(bone.Rotation.X, bone.Rotation.Y, bone.Rotation.Z, bone.Rotation.W))
                * Matrix4X4.CreateTranslation(bone.Position);
            Assert.Equal(plain, bone.LocalMatrix);
            Assert.Equal(plain * world, FastMatrix.Multiply(bone.LocalMatrix, world));
            world = i % 20 == 0 ? Matrix4X4<double>.Identity : plain * world;
        }
    }
}
