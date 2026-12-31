using System.Numerics;
using Arch.Core;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class AnimationAndParkourTests
{
    [Fact]
    public void SpaceCrossed_RotatesClimbWallNormalVelocityAndYaw()
    {
        var move = new CombatMovementComponent
        {
            Mode = MovementMode.Climb,
            WallNormal = Vector3.UnitZ,      // wall faces +Z, climber faces -Z
            Velocity = new Vector3(1f, 2f, 0f),
            Yaw = CombatMovementSystem.YawOf(Vector3.UnitY, -Vector3.UnitZ)
        };

        // Cross into a ship origin rotated +90 degrees around Y
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.5f);
        var ev = new SpaceCrossedEvent(Vector3D<double>.Zero, Vector3D<double>.Zero, turn);

        CombatMovementSystem.TransformMovementForSpace(Entity.Null, ref move, in ev);

        // WallNormal (+Z rotated +90 deg around Y -> +X) and Yaw must now face -WallNormal (-X)
        Vector3 expectedNormal = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, turn));
        Assert.True(Vector3.Distance(move.WallNormal, expectedNormal) < 1e-4f, $"Expected {expectedNormal}, got {move.WallNormal}");
        float expectedYaw = CombatMovementSystem.YawOf(Vector3.UnitY, -expectedNormal);
        Assert.InRange(MathF.Abs(move.Yaw - expectedYaw), 0f, 1e-3f);

        Vector3 expectedVel = Vector3.Transform(new Vector3(1f, 2f, 0f), turn);
        Assert.True(Vector3.Distance(move.Velocity, expectedVel) < 1e-4f);
    }

    [Fact]
    public void TwoBoneSolver_ExplicitPoleDirectsKneeForward_AndFixedHingeClampsCapsuleSpin()
    {
        Vector3[] pos = [new(0f, 1.0f, 0f), new(0f, 0.55f, 0.05f), new(0f, 0.10f, 0f)];
        float[] len = [0.46f, 0.46f];
        var settings = new FabrikSolver.TwoBoneSettings
        {
            MinBend = 0f,
            MaxBend = 150f * MathF.PI / 180f,
            HasPole = true,
            Pole = new Vector3(0f, 0.6f, 0.8f), // forward (+Z) knee pole
            KeepCurrentPlane = false
        };

        // Place a capsule right in front of the knee to trigger TurnOutOfCapsules
        var capsule = new FabrikSolver.Capsule { A = new Vector3(0f, 0.55f, 0.25f), B = new Vector3(0f, 0.65f, 0.25f), Radius = 0.22f };
        ReadOnlySpan<FabrikSolver.Capsule> caps = [capsule];

        var res = FabrikSolver.SolveTwoBone(pos, len, new Vector3(0f, 0.22f, 0f), settings, caps, 0.001f, out _);
        Assert.NotEqual(FabrikSolver.Result.Skipped, res);

        // Knee must still point predominantly forward (+Z) because fixed hinge clamps capsule spin to <= ~26 deg!
        Vector3 kneeOffset = pos[1] - new Vector3(0f, pos[1].Y, 0f);
        Assert.True(kneeOffset.Z > 0.05f, $"Knee should stay pointing forward (+Z), got {kneeOffset}");
    }

    [Fact]
    public void SquadAi_IssuesComplementarySuppressAndFlankOrders_AndPlaneAeroGeneratesLiftAndThrust()
    {
        var centroid = new Vector3D<double>(0, 0, 0);
        var enemy = new Vector3D<double>(0, 0, 20);

        Asswipe.Client.Systems.AI.SquadAiSystem.ComputeTacticalOrders(
            Asswipe.Shared.Components.AI.FactionId.Red, centroid, enemy, true, 0f, 1,
            Asswipe.Shared.Components.AI.SquadRole.Gunner, out var gunnerOrder, out _);
        Asswipe.Client.Systems.AI.SquadAiSystem.ComputeTacticalOrders(
            Asswipe.Shared.Components.AI.FactionId.Purple, centroid, enemy, true, 0f, 2,
            Asswipe.Shared.Components.AI.SquadRole.Flanker, out var flankL, out var pL);
        Asswipe.Client.Systems.AI.SquadAiSystem.ComputeTacticalOrders(
            Asswipe.Shared.Components.AI.FactionId.Blue, centroid, enemy, true, 0f, 3,
            Asswipe.Shared.Components.AI.SquadRole.Flanker, out var flankR, out var pR);

        Assert.Equal(Asswipe.Shared.Components.AI.SquadOrder.Suppress, gunnerOrder);
        Assert.Equal(Asswipe.Shared.Components.AI.SquadOrder.FlankLeft, flankL);
        Assert.Equal(Asswipe.Shared.Components.AI.SquadOrder.FlankRight, flankR);
        Assert.True(pL.X > 1.0 && pR.X < -1.0, $"Flankers should split to opposite sides of enemy: L={pL.X}, R={pR.X}");

        // PlaneAeroSystem: forward flight (-Z at 30 m/s) with wings + jet thrusters generates positive lift (+Y) and extra forward thrust (-Z).
        var aero = Asswipe.Shared.Systems.Space.PlaneAeroSystem.ComputeAeroAcceleration(
            localVel: new Vector3(0f, 0f, -30f),
            askedPush: new Vector3(0f, 0f, -10f),
            wingLift: 12f,
            wingDrag: 1.0f,
            thrusterPush: 11f);
        Assert.True(aero.Y > 5f, $"Expected strong wing lift (+Y), got {aero.Y}");
        Assert.True(aero.Z < -5f, $"Expected jet thruster boost (-Z), got {aero.Z}");
    }
}
