using System.Numerics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the corpse scenario once for all the corpse tests.</summary>
public sealed class CorpseRun
{
    public readonly ScenarioRun Run = new("corpses", ScenarioRun.Timeout(12));
}

/// <summary>Dead bodies in the real game sleep where they came to rest, and wake when something changes.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class CorpseTests(CorpseRun fixture) : IClassFixture<CorpseRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void BonesFollowTheirBodies() { _run.Assert("arena"); _run.Assert("bones.follow"); }

    [Fact] public void ACorpseFallsAsleepAndKeepsItsPose() { _run.Assert("sleeps"); _run.Assert("pose.holds"); _run.Assert("bystander"); }

    [Fact] public void AHitWakesIt() { _run.Assert("wakes.hit"); _run.Assert("sleeps.again"); }

    [Fact] public void ItFallsWhenItsFloorGoes() => _run.Assert("wakes.floor");

    [Fact] public void ItFloatsWhenGravityGoes() => _run.Assert("wakes.gravity");

    [Fact] public void APlanetKeepsGroundUnderWhatSleeps() { _run.Assert("planet"); _run.Assert("planet.ground-stays"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>A physics step uses one thread until enough bodies move.</summary>
public sealed class PhysicsThreadingTests
{
    [Fact]
    public void ACrowdGetsMoreThreads()
    {
        var physics = new Core().PhysicsContext;
        physics.ThreadsFromBodies = 3;
        var shape = new Sphere(0.5f);
        var index = physics.Simulation.Shapes.Add(shape);
        for (int i = 0; i < 3; i++)
        {
            Assert.False(physics.Threaded);
            physics.Simulation.Bodies.Add(BodyDescription.CreateDynamic(new RigidPose(new Vector3(i * 3, 0, 0)), shape.ComputeInertia(1f), index, 0.01f));
        }
        Assert.True(physics.Threaded);
        physics.Update(1f / 60f);
        physics.Threading = PhysicsThreading.One;
        Assert.False(physics.Threaded);
        physics.Update(1f / 60f);
        physics.Threading = PhysicsThreading.All;
        physics.ThreadsFromBodies = 100;
        Assert.True(physics.Threaded);
    }
}
