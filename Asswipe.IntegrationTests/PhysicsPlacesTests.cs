using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Gravity;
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
    // Some way off in the map, and on the far side of an Earth.
    public static TheoryData<double, double, double> Fars => new() { { 3000.123, 40.5, -2999.75 }, { 6371000.123, 40.5, -6371000.75 } };

    private static (PhysicsContext Context, BepuPhysicsSystem Bepu) Create()
    {
        var core = new Core();
        // Nothing pulls by itself. This is 1 g straight down everywhere.
        core.PhysicsContext.GravityCallbacks.Field.Set([new Asswipe.Shared.Data.Gravity.GravityPlanet(new(0, -1e12, 0), 1f, double.PositiveInfinity, 0)], []);
        // Only its physics is needed, not the systems it works with in the game.
        Asswipe.Engine.InjectionContext.SuppressAutoInject = true;
        var bepu = new BepuPhysicsSystem { Core = core };
        Asswipe.Engine.InjectionContext.SuppressAutoInject = false;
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

    [Theory]
    [MemberData(nameof(Fars))]
    public void WhatRestsStaysWhereItIsWhenPhysicsCountsFromElsewhere(double x, double y, double z)
    {
        var Far = new Vector3D<double>(x, y, z);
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

    [Theory]
    [MemberData(nameof(Fars))]
    public void RaysHitTheSameSpotFromEverywhere(double x, double y, double z)
    {
        var Far = new Vector3D<double>(x, y, z);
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

    [Theory]
    [MemberData(nameof(Fars))]
    public void ATetherPullsToTheSamePlace(double x, double y, double z)
    {
        var Far = new Vector3D<double>(x, y, z);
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

    private const int Town = 3;
    private static readonly Vector3D<double> FarSide = new(0, -12_742_000, 0);

    private static (PhysicsContext Physics, BepuPhysicsSystem Bepu, SpaceMap Map) WithTown()
    {
        var (physics, bepu) = Create();
        var map = new SpaceMap(8000);
        map.Hold(0, new(0, -6_371_000, 0), 6_371_000 * 1.15, 6_371_000 - 11_700);
        map.Add(Town);
        physics.Places.InSmall = at => SpaceMap.IsSmall(map.SlotAt(at));
        physics.Places.SmallExtent = map.Extent;
        // Gravity as in the game: each space for itself.
        physics.GravityCallbacks.Field.Spaces = map;
        physics.GravityCallbacks.Field.Set([new GravityPlanet(map.Middle(Town) - new Vector3D<double>(0, 1000, 0), 1f, double.PositiveInfinity, Town)], []);
        return (physics, bepu, map);
    }

    [Fact]
    public void ATownWorksSeenFromTheFarSideOfAnEarth()
    {
        var (physics, bepu, map) = WithTown();
        int town = map.FreeFor(4000);
        map.Close(Town);
        map.Add(town);
        var middle = map.Middle(town);
        physics.GravityCallbacks.Field.Set([new GravityPlanet(middle - new Vector3D<double>(0, 1000, 0), 1f, double.PositiveInfinity, town)], []);
        bepu.AddStaticBox(middle - new Vector3D<double>(0, 0.5, 0), new Vector3(50, 1, 50));

        foreach (var up in new[] { -Vector3.UnitY, Vector3.Normalize(Vector3.One), Vector3.UnitX })
        {
            physics.Places.MoveTo(FarSide, up);
            Assert.True((physics.Places.Out(physics.Places.In(middle)) - middle).Length < 0.01);
            Assert.True((physics.Places.Out(physics.Places.In(FarSide + new Vector3D<double>(3, 2, 1))) - FarSide - new Vector3D<double>(3, 2, 1)).Length < 1e-3);
            var ball = Ball(physics, middle + new Vector3D<double>(0, 2, 0));
            for (int i = 0; i < 180; i++) physics.Update(Step);
            Assert.InRange(At(physics, ball).Y - middle.Y, 0.44, 0.56); // it fell, and lies on the floor
            Assert.True(bepu.RaycastWorld(middle + new Vector3D<double>(5, 2, 0), -Vector3.UnitY, 10f, out var hit));
            Assert.Equal(2f, hit.Distance, 0.02f);
            // Going there changes nothing.
            var rest = At(physics, ball);
            physics.Places.MoveTo(middle);
            Assert.True((At(physics, ball) - rest).Length < 1e-3);
            physics.Simulation.Bodies.Remove(ball);
        }
    }

    [Fact]
    public void WhatIsTooFarOffWaitsWhereItIs()
    {
        var (physics, bepu, _) = WithTown();
        var at = new Vector3D<double>(1.2345, 30.5, -2.3456); // on the ground of the planet, not in a town
        var ball = Ball(physics, at);
        physics.Places.MoveTo(FarSide, -Vector3.UnitY);
        for (int i = 0; i < 60; i++) physics.Update(Step);
        Assert.Equal(1, physics.Places.Waiting);
        Assert.True((bepu.GetPose(ball).Position - at).Length < 1e-4, $"{bepu.GetPose(ball).Position}");
        physics.Places.MoveTo(default);
        Assert.Equal(0, physics.Places.Waiting);
        Assert.True((At(physics, ball) - at).Length < 1e-4);

        // Put far off on purpose, it is just as exact. And a new body with an old handle doesn't inherit anything.
        bepu.Teleport(ball, new WorldPose(FarSide + at, Quaternion.Identity));
        physics.Update(Step);
        physics.Places.MoveTo(FarSide);
        Assert.True((At(physics, ball) - FarSide - at).Length < 1e-4);
        physics.Places.MoveTo(default);
        physics.Simulation.Bodies.Remove(ball);
        var other = Ball(physics, at);
        Assert.Equal(ball, other);
        physics.Update(Step);
        Assert.Equal(0, physics.Places.Waiting);
        Assert.True((bepu.GetPose(other).Position - at).Length < 0.01);
    }

    [Fact]
    public void AnOrbitalBodyOverheadDoesNotCollideWithSmallSpaces()
    {
        var (physics, bepu, map) = WithTown();
        int town = map.FreeFor(4000);
        map.Close(Town);
        map.Add(town);
        var middle = map.Middle(town);
        bepu.AddStaticBox(middle - new Vector3D<double>(0, 0.5, 0), new Vector3(50, 1, 50));

        // Camera on the far side of Earth looking out along up = -UnitY; an orbital craft sits 92 km overhead along +up.
        var up = -Vector3.UnitY;
        physics.Places.MoveTo(FarSide, up);
        var orbital = FarSide + (up * 92_000f).ToDouble();
        var local = physics.Places.In(orbital);
        Assert.True((physics.Places.Out(local) - orbital).Length < 1e-2, $"orbital mapped to {physics.Places.Out(local)}");
        // Small space sits underground (-up), not overhead (+up), so local coords are far apart.
        Assert.True(Vector3.Distance(local, physics.Places.In(middle)) > 100_000f);
    }
}
