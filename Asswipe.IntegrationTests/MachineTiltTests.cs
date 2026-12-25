using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What is fitted to a machine, and what is measured on a body, turns with it wherever it stands on a planet.</summary>
public sealed class MachineTiltTests
{
    /// <summary>Upright on top of a planet, on its sides, underneath, and in between.</summary>
    public static TheoryData<float, float, float> Ups => new() { { 0, 1, 0 }, { 1, 0, 0 }, { -1, 0, 0 }, { 0, 0, 1 }, { 0, 0, -1 }, { 0, -1, 0 }, { 0.6f, 0.5f, -0.62f }, { 0.99f, 0.1f, 0.1f } };

    private static void Close(Vector3 wanted, Vector3 got) => Assert.True(Vector3.Distance(wanted, got) < 1e-3f, $"{got}, not {wanted}");

    [Theory, MemberData(nameof(Ups))]
    public void TheBoardBayTurnsWithItsMachine(float x, float y, float z)
    {
        var up = Vector3.Normalize(new Vector3(x, y, z));
        foreach (float yaw in new[] { 0f, 0.7f, 2.2f, -1.6f })
            foreach (var normal in new[] { Vector3.UnitZ, -Vector3.UnitZ, Vector3.UnitX, Vector3.Normalize(new Vector3(0f, 0.6f, 0.8f)) })
            {
                var bay = new BoardBayComponent { Center = new Vector3(0.1f, 0.33f, 0.4f), Normal = normal };
                var flat = BoardBays.FrameOf(new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One }, in bay);
                var stands = new TransformComponent { Position = new Vector3D<double>(7, 1, -3), Rotation = CombatMovementSystem.Orientation(up, yaw), Scale = Vector3.One };
                var frame = BoardBays.FrameOf(in stands, in bay);
                Close(Vector3.Transform(flat.Right, stands.Rotation), frame.Right);
                Close(Vector3.Transform(flat.Up, stands.Rotation), frame.Up);
                Close(Vector3.Transform(flat.Normal, stands.Rotation), frame.Normal);
                Close(Vector3.Transform(flat.Center.ToFloat(), stands.Rotation), (frame.Center - stands.Position).ToFloat());
            }
    }

    [Theory, MemberData(nameof(Ups))]
    public void TheReachCircleLiesOnTheFloorAndABuiltMachineStandsOnIt(float x, float y, float z)
    {
        var up = Vector3.Normalize(new Vector3(x, y, z));
        var (side, along) = Upright.Floor(up);
        Assert.Equal(0f, Vector3.Dot(side, up), 1e-3f);
        Assert.Equal(0f, Vector3.Dot(along, up), 1e-3f);
        Assert.Equal(0f, Vector3.Dot(side, along), 1e-3f);

        var to = side * 0.8f - along * 1.5f + up * 1.3f; // from the machine to the builder's shoulders
        var turn = Upright.Facing(up, to);
        Close(up, Vector3.Transform(Vector3.UnitY, turn));
        Close(Vector3.Normalize(Upright.Level(to, up)), Vector3.Transform(Vector3.UnitZ, turn));
    }

    [Theory, MemberData(nameof(Ups))]
    public void ShouldersAreOverTheFeet(float x, float y, float z)
    {
        var up = Vector3.Normalize(new Vector3(x, y, z));
        using var world = World.Create();
        var body = world.Create(new CombatMovementComponent(), new TransformComponent { Position = new Vector3D<double>(5, 6, 7), Rotation = CombatMovementSystem.Orientation(up, 1.1f), Scale = Vector3.One });
        Close(up * 1.3f, (CombatMovementSystem.Above(body, 1.3f) - new Vector3D<double>(5, 6, 7)).ToFloat());
    }
}
