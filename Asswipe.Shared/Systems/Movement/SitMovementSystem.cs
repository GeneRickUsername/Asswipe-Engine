using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Furniture;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Gravity;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// Keeps a body in the chair it sits in, wherever the chair goes and whichever way up it is (a limp or dead one too, if the chair has a belt), and puts it on its feet beside the
/// chair when it gets up. <see cref="CombatMovementSystem"/> asks it before anything else.
/// </summary>
public sealed class SitMovementSystem : EntitySystem
{
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private FloatMovementSystem _floating = default!;

    /// <summary>How high over the feet (m) it looks for walls and the floor beside the chair, and how far off a wall it stands.</summary>
    private const float ProbeHeight = 1.1f, Clearance = 0.3f;
    /// <summary>How far (m) from the seat it stands up.</summary>
    private const float StepOff = 0.7f;
    /// <summary>How much higher or lower (m) than the chair the floor beside it can be.</summary>
    private const float Step = 0.35f;
    private static readonly Vector3[] Sides = [Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitX, -Vector3.UnitZ];

    /// <summary>One step of a body that sits. False when it doesn't, so that it moves by itself.</summary>
    public bool Sit(Entity body, ref CombatMovementComponent move, ref TransformComponent transform, float dt)
    {
        bool limp = ChairSystem.LimpOrDead(body);
        if (limp && !Chairs.Buckled(body) || !body.Has<SeatedComponent>() || !Chairs.IsChair(body.Get<SeatedComponent>().Chair))
        {
            if (move.Mode != MovementMode.Sit) return false;
            if (!limp) StandBeside(body, ref transform);
            // As after a fall, it finds its footing anew.
            move.Mode = MovementMode.Disabled;
            move.CarryVelocity = Vector3.Zero;
            return false;
        }

        ref var seated = ref body.Get<SeatedComponent>();
        var t = seated.Chair.Get<TransformComponent>();
        var chair = seated.Chair.Get<ChairComponent>();
        var place = Chairs.Place(t, chair);
        var back = Quaternion.Inverse(t.Rotation);
        if (move.Mode != MovementMode.Sit)
        {
            Enter(ref move);
            seated.Time = 0f;
            seated.From = Vector3.Transform((transform.Position - place).ToFloat(), back);
            seated.FromTurn = Quaternion.Normalize(back * transform.Rotation);
        }
        seated.Time += dt;
        float down = Math.Clamp(seated.Time / MathF.Max(0.01f, chair.SitTime), 0f, 1f);
        down = down * down * (3f - 2f * down);

        var at = place + Vector3.Transform(seated.From * (1f - down), t.Rotation).ToDouble();
        var stance = Quaternion.Normalize(t.Rotation * Quaternion.Slerp(seated.FromTurn, Quaternion.Identity, down));
        var turn = Quaternion.Normalize(stance * Quaternion.Inverse(transform.Rotation));
        // Where it looks turns with it.
        if (new Vector3(turn.X, turn.Y, turn.Z).Length() < 1e-5f) turn = Quaternion.Identity;
        _gravity.Turn(body, ref move, ref transform, at, turn, 0f);
        MovementManeuvers.StepCrouch(ref move, default, dt);
        if (body.Has<BodyUpComponent>()) (body.Get<BodyUpComponent>().Held, body.Get<BodyUpComponent>().Drift) = (false, Vector3.Zero);
        move.Velocity = move.PendingHitVelocity = Vector3.Zero;
        move.Intent.Jump = false;
        return true;
    }

    private static void Enter(ref CombatMovementComponent move)
    {
        move.Mode = MovementMode.Sit;
        move.Grounded = false;
        move.Maneuver = Maneuver.None;
        move.FallTime = 0f;
        MovementManeuvers.DropGetUp(ref move);
        move.SquaredUp = move.HasGroundPush = move.HoldFacing = false;
        move.Tilt = Vector2.Zero;
    }

    /// <summary>In front of the chair, or at another side of it when there is a wall or no floor there.</summary>
    private void StandBeside(Entity body, ref TransformComponent transform)
    {
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, transform.Rotation));
        var chest = transform.Position + (up * ProbeHeight).ToDouble();
        bool floats = _floating.Weightless(body, chest);
        foreach (var side in Sides)
        {
            Vector3 way = Vector3.Transform(side, transform.Rotation);
            if (Core.WorldQuery.RaycastWorld(chest, way, StepOff + Clearance, out _)) continue;
            var there = chest + (way * StepOff).ToDouble();
            float drop = ProbeHeight;
            if (Core.WorldQuery.RaycastWorld(there, -up, ProbeHeight + Step, out var floor)) drop = floor.Distance;
            else if (!floats) continue;
            if (drop < ProbeHeight - Step) continue;
            transform.Position = there - (up * drop).ToDouble();
            return;
        }
    }
}
