using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Movement;
using Asswipe.Shared.Systems.Gravity;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// Moves a body where nothing pulls. It flies straight on and tumbles about its center of mass until it can reach something: then
/// the keys move it along that, block holds on, and jump pushes off the way it looks. Without anything in reach it can only turn
/// itself. At a machine it uses, its hands bring it to its place there and turn it upright to the machine. <see cref="CombatMovementSystem"/> asks it first, and walks when it says no.
/// </summary>
public sealed class FloatMovementSystem : EntitySystem
{
    [Dependency] private GravitySystem _gravity = default!;

    private const float Degrees = MathF.PI / 180f;
    /// <summary>How fast a body that is stuck in something comes out of it (a share of the way, each second).</summary>
    private const float Unstick = 10f;
    /// <summary>How far from its place at a machine a body can still pull itself there (m).</summary>
    public const float StationReach = 3f;
    /// <summary>How fast it goes there and turns upright (a share of what is left, each second), and the most it turns (radians a second).</summary>
    private const float StationRate = 3f, StationTurn = 2.5f;

    private FloatRulesPrototype? _rules;

    public FloatRulesPrototype Rules => _rules ??= Proto.TryIndex<FloatRulesPrototype>(FloatRulesPrototype.DefaultId) ?? new FloatRulesPrototype();

    /// <summary>One step of a body that floats. False when something pulls it, so that it walks or falls.</summary>
    public bool Step(Entity body, ref CombatMovementComponent move, ref TransformComponent transform, float dt)
    {
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, transform.Rotation));
        float height = Asswipe.Shared.Physics.BodyCenterOfMass.LiveCenterHeight(body, in move, up, Proto, _gravity.Rules.CenterHeight);
        var center = transform.Position + (up * height).ToDouble();
        Vector3 pull = _gravity.At(center);
        if (!Weightless(body, pull))
        {
            if (move.Mode == MovementMode.Float) Land(body, ref move);
            return false;
        }
        if (move.Mode != MovementMode.Float) Lift(body, ref move);

        bool stationed = Station(body, center, height, out var place, out var stance);
        // Whatever else it was crouched for, it straightens out.
        MovementManeuvers.StepCrouch(ref move, new MovementIntent { Stoop = stationed ? move.Intent.Stoop : 0f }, dt);
        var rules = Rules;
        var motion = new FloatMotion(move.Velocity, body.Get<FloatingComponent>().Spin);
        motion = motion with { Velocity = motion.Velocity + (pull * TurningFrame.Gravity + _gravity.DriftAt(center, motion.Velocity)) * dt };
        motion = motion.Pushed(up * rules.HitHeight, move.PendingHitVelocity, rules.Gyration);
        move.PendingHitVelocity = Vector3.Zero;

        var intent = move.Intent;
        bool looks = body.Has<AimComponent>() && body.Get<AimComponent>() is { Initialized: true };
        Vector3 look = looks ? LookOf(up, body.Get<AimComponent>()) : Vector3.Transform(Vector3.UnitZ, transform.Rotation);
        Vector3 side = Vector3.Normalize(Vector3.Cross(CombatMovementSystem.Forward(up, looks ? body.Get<AimComponent>().Yaw : move.Yaw), up));
        Vector3 wish = look * intent.Move.Y + side * intent.Move.X;
        if (wish.LengthSquared() > 1f) wish = Vector3.Normalize(wish);
        if (stationed)
        {
            var off = stance * Quaternion.Inverse(transform.Rotation);
            if (off.W < 0f) off = -off;
            var axis = new Vector3(off.X, off.Y, off.Z);
            float angle = 2f * MathF.Acos(MathF.Min(1f, off.W));
            Vector3 spin = axis.LengthSquared() > 1e-10f ? Vector3.Normalize(axis) * MathF.Min(StationTurn, angle * StationRate) : Vector3.Zero;
            Vector3 speed = place * StationRate;
            if (speed.Length() > rules.PushSpeed) speed *= rules.PushSpeed / speed.Length();
            motion = motion.Held(speed, spin, rules.Push * dt, rules.Steady * dt);
        }
        else if (Nearest(center, transform.Rotation, motion.Velocity, rules.Reach, out Vector3 away))
        {
            // Off with the legs, away from what they push on.
            if (intent.Jump) motion = new FloatMotion(Vector3.Normalize(Vector3.Dot(look, away) > -0.1f ? look : away) * rules.Leap, Vector3.Zero);
            else if (intent.Grip || intent.Move != Vector2.Zero) motion = motion.Held(wish * rules.PushSpeed, rules.Push * dt, rules.Steady * dt);
        }

        motion = Bump(ref center, up, height, motion, dt);
        center += (motion.Velocity * dt).ToDouble();

        float rate = motion.Spin.Length();
        var turn = rate > 1e-5f ? Quaternion.CreateFromAxisAngle(motion.Spin / rate, rate * dt) : Quaternion.Identity;
        // Only a body that isn't tumbling can turn where it wants.
        if (looks && !stationed && move.FollowLook && rate < rules.SelfTurn * Degrees) turn = Quaternion.Concatenate(turn, TowardLook(up, move.Yaw, ref body.Get<AimComponent>(), dt));
        _gravity.Turn(body, ref move, ref transform, center, turn, height);
        if (looks && stationed)
        {
            // The mouse is on the panel, so the look goes with the body.
            ref var aim = ref body.Get<AimComponent>();
            (aim.Yaw, aim.Pitch) = (move.Yaw, 0f);
        }

        body.Get<FloatingComponent>().Spin = motion.Spin;
        move.Velocity = motion.Velocity;
        move.Intent.Jump = false;
        return true;
    }

    /// <summary>The way (m) from a body's middle to where it belongs at the machine it uses, and how it stands there.</summary>
    private bool Station(Entity body, in Vector3D<double> center, float height, out Vector3 way, out Quaternion stance)
    {
        (way, stance) = (default, Quaternion.Identity);
        if (!body.Has<MachineStationComponent>() || body.Has<HeldInPlaceComponent>()) return false;
        var station = body.Get<MachineStationComponent>();
        var machine = station.Machine;
        if (!machine.IsAlive() || !machine.Has<MachineComponent>() || !machine.Has<TransformComponent>() || station.Board && !machine.Has<BoardBayComponent>()) return false;

        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, machine.Get<TransformComponent>().Rotation));
        var (spot, front) = MachineStand.Spot(Core.World, machine, station.Board);
        Vector3 Lifted(in Vector3D<double> to, in Vector3D<double> from) => (to - from).ToFloat() + up * height;
        way = Lifted(spot, center);
        if (way.Length() > StationReach) return false;
        stance = CombatMovementSystem.Orientation(up, CombatMovementSystem.YawOf(up, -front));
        var next = MachineStand.Way(Core.World, machine, center, board: station.Board).Next;
        if (next == spot)
        {
            if (!station.Board) way -= front * MachineStand.FloatNearer;
            return true;
        }
        // Round the machine first, at the height it is at.
        way = Lifted(next, center);
        way -= up * Vector3.Dot(way, up);
        return true;
    }

    /// <summary>Nothing pulls on this body at that place, and no boots hold it.</summary>
    public bool Weightless(Entity body, in Vector3D<double> center) => Weightless(body, _gravity.At(center));

    private bool Weightless(Entity body, Vector3 pull) =>
        pull.Length() < _gravity.Rules.Weightless && !(body.Has<BodyUpComponent>() && body.Get<BodyUpComponent>().Held);

    private void Lift(Entity body, ref CombatMovementComponent move)
    {
        move.Mode = MovementMode.Float;
        move.Grounded = false;
        move.Maneuver = Maneuver.None;
        move.FallTime = 0f;
        MovementManeuvers.DropGetUp(ref move);
        move.SquaredUp = move.HasGroundPush = move.HoldFacing = false;
        if (!body.Has<FloatingComponent>()) AddComponent(body, new FloatingComponent());
        else body.Get<FloatingComponent>().Spin = Vector3.Zero;
    }

    private static void Land(Entity body, ref CombatMovementComponent move)
    {
        move.Mode = MovementMode.Airborne;
        if (body.Has<FloatingComponent>()) body.Get<FloatingComponent>().Spin = Vector3.Zero;
    }

    private static Vector3 LookOf(Vector3 up, in AimComponent aim) => CombatMovementSystem.Forward(up, aim.Yaw) * MathF.Cos(aim.Pitch) + up * MathF.Sin(aim.Pitch);

    /// <summary>Turns the body about its own axes toward where it looks. What it turns up or down comes off the look's pitch.</summary>
    private Quaternion TowardLook(Vector3 up, float yaw, ref AimComponent aim, float dt)
    {
        float most = Rules.SelfTurn * Degrees * dt, slack = Rules.LookSlack * Degrees;
        float Part(float off) => MathF.CopySign(MathF.Min(most, MathF.Max(0f, MathF.Abs(off) - slack)), off);
        float around = Part(LaneMath.WrapAngle(aim.Yaw - yaw)), raise = Part(aim.Pitch);
        var turn = Quaternion.CreateFromAxisAngle(up, around);
        // The look keeps its direction while the body comes round under it.
        aim.Yaw -= around;
        if (raise == 0f) return turn;
        aim.Pitch -= raise;
        Vector3 right = Vector3.Normalize(Vector3.Cross(CombatMovementSystem.Forward(up, aim.Yaw + around), up));
        return Quaternion.Concatenate(turn, Quaternion.CreateFromAxisAngle(right, raise));
    }

    private static readonly Vector3[] Sides = [Vector3.UnitY, -Vector3.UnitY, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ];

    /// <summary>The nearest thing that hands or feet can reach, and the way off it.</summary>
    private bool Nearest(in Vector3D<double> center, Quaternion rotation, Vector3 velocity, float reach, out Vector3 away)
    {
        away = default;
        float nearest = reach;
        foreach (var side in Sides.Append(velocity))
        {
            Vector3 way = side == velocity ? velocity : Vector3.Transform(side, rotation);
            if (way.LengthSquared() < 1e-4f || !Core.WorldQuery.RaycastWorld(center, Vector3.Normalize(way), nearest, out var hit)) continue;
            (nearest, away) = (hit.Distance, hit.Normal);
        }
        return away != default;
    }

    /// <summary>Stops the middle, head and feet at what is solid, and brings a body that is stuck in something out of it.</summary>
    private FloatMotion Bump(ref Vector3D<double> center, Vector3 up, float height, FloatMotion motion, float dt)
    {
        var rules = Rules;
        foreach (float along in (ReadOnlySpan<float>)[0f, rules.Head, rules.Radius - height])
        {
            Vector3 from = up * along, moves = motion.At(from);
            float speed = moves.Length();
            if (speed < 1e-4f) continue;
            // From the middle, so that a head or foot that is through a wall already still finds it.
            if (Core.WorldQuery.RaycastWorld(center + from.ToDouble(), moves / speed, speed * dt + rules.Radius, out var wall)) motion = motion.Bounced(from, wall.Normal, rules.Bounce, rules.Gyration);
        }
        Vector3 out_ = Vector3.Zero;
        foreach (var (way, extent) in (ReadOnlySpan<(Vector3, float)>)[(up, rules.Head + 0.1f), (-up, height)])
            if (Core.WorldQuery.RaycastWorld(center, way, extent, out var hit) && Vector3.Dot(hit.Normal, way) < 0f) out_ += hit.Normal * ((extent - hit.Distance) * -Vector3.Dot(hit.Normal, way));
        foreach (var flat in Sides)
            if (Core.WorldQuery.RaycastWorld(center, flat, rules.Radius, out var hit)) out_ += hit.Normal * (rules.Radius - hit.Distance) * MathF.Max(0f, -Vector3.Dot(hit.Normal, flat));
        center += (out_ * MathF.Min(1f, Unstick * dt)).ToDouble();
        return motion;
    }
}
