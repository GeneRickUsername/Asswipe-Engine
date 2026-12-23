using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Systems.Physics;
using BepuPhysics;
using BepuPhysics.Constraints;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Physics counts from a place near whoever is looking. Moving that place changes nothing in the world.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class PhysicsPlacesTests
{
    private const float Step = 1f / 60f;
    private static readonly Vector3D<double> Far = new(3000.123, 40.5, -2999.75);

    private static (PhysicsContext Context, BepuPhysicsSystem Bepu) Create()
    {
        var core = new Core();
        var bepu = new BepuPhysicsSystem();
        typeof(BepuPhysicsSystem).GetField("_physics", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(bepu, core.PhysicsContext);
        return (core.PhysicsContext, bepu);
    }

    private static BodyHandle Ball(PhysicsContext physics, in Vector3D<double> at)
    {
        var shape = new BepuPhysics.Collidables.Sphere(0.5f);
        return physics.Simulation.Bodies.Add(BodyDescription.CreateDynamic(new RigidPose(physics.Places.In(at)), shape.ComputeInertia(2f), physics.Simulation.Shapes.Add(shape), 0.01f));
    }

    private static Vector3D<double> At(PhysicsContext physics, BodyHandle ball) => physics.Places.Out(physics.Simulation.Bodies[ball].Pose.Position);

    [Fact]
    public void APatchStaysUntilItIsLeftForGood()
    {
        const double width = 1024, leave = 0.75;
        Vector3D<double> Next(Vector3D<double> now, double x) => SpacePatch.Middle(now, new Vector3D<double>(x, 0, 0), width, leave);
        Assert.Equal(default, Next(default, 700));
        var over = Next(default, 800);
        Assert.Equal(new Vector3D<double>(1024, 0, 0), over);
        Assert.Equal(over, Next(over, 500)); // walking to and fro over the border doesn't switch to and fro
        Assert.Equal(default, Next(over, 200));
        Assert.Equal(new Vector3D<double>(8192, 0, 0), Next(over, 8000));
        Assert.Equal(over, Next(over, double.NaN));
    }

    [Fact]
    public void WhatRestsStaysWhereItIsWhenPhysicsCountsFromElsewhere()
    {
        var (physics, bepu) = Create();
        physics.Places.MoveTo(Far + new Vector3D<double>(90, 0, 0));
        bepu.AddStaticBox(Far - new Vector3D<double>(0, 0.5, 0), new Vector3(50, 1, 50));
        var ball = Ball(physics, Far + new Vector3D<double>(0, 0.6, 0));
        for (int i = 0; i < 240; i++) physics.Simulation.Timestep(Step);
        var rest = At(physics, ball);
        Assert.InRange(rest.Y - Far.Y, 0.45, 0.55);

        bool awake = physics.Simulation.Bodies[ball].Awake;
        physics.Places.MoveTo(Far);
        Assert.Equal(awake, physics.Simulation.Bodies[ball].Awake);
        Assert.True((At(physics, ball) - rest).Length < 1e-4);
        physics.Simulation.Awakener.AwakenBody(ball);
        for (int i = 0; i < 60; i++) physics.Simulation.Timestep(Step);
        Assert.True((At(physics, ball) - rest).Length < 2e-3, $"moved {At(physics, ball) - rest}");
    }

    [Fact]
    public void RaysHitTheSameSpotFromEverywhere()
    {
        var (physics, bepu) = Create();
        bepu.AddStaticBox(Far, new Vector3(4, 1, 4));
        Assert.Equal(3.0, Hit(), 2e-3);
        physics.Places.MoveTo(Far + new Vector3D<double>(60, 0, 0));
        Assert.Equal(3.0, Hit(), 2e-5);

        double Hit()
        {
            Assert.True(bepu.RaycastWorld(Far + new Vector3D<double>(0.3, 3.5, 0.2), -Vector3.UnitY, 10f, out var hit));
            return hit.Distance;
        }
    }

    [Fact]
    public void ATetherPullsToTheSamePlace()
    {
        var (physics, _) = Create();
        physics.Places.MoveTo(Far);
        var ball = Ball(physics, Far);
        var to = Far + new Vector3D<double>(1, 2, 0);
        var pull = physics.Simulation.Solver.Add(ball, new OneBodyLinearServo { Target = physics.Places.In(to), ServoSettings = new ServoSettings(10f, 1f, 5000f), SpringSettings = new SpringSettings(5f, 1f) });
        physics.Places.Tether(pull, to);
        physics.Places.MoveTo(Far + new Vector3D<double>(500, 0, 0));
        for (int i = 0; i < 180; i++) physics.Simulation.Timestep(Step);
        Assert.True((At(physics, ball) - to).Length < 0.05, $"{At(physics, ball) - to} off");
    }
}
