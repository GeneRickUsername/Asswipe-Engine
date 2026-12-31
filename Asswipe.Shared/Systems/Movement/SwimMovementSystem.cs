using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Data.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Movement;
using Asswipe.Shared.Systems.Ocean;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// Moves a body in water too deep to stand in, also where that comes into an open ship or car. It stays up with its head out, goes along with the waves and currents, swims the way
/// the keys say, and dives when it looks down. <see cref="CombatMovementSystem"/> asks it before it walks.
/// </summary>
public sealed class SwimMovementSystem : EntitySystem
{
    [Dependency] private SeaSystem _sea = default!;

    private const float Degrees = MathF.PI / 180f;
    /// <summary>Going up faster than this (m/s) a body is still on its way out of the water.</summary>
    private const float Leaving = 0.5f;

    private SwimRulesPrototype? _rules;

    public SwimRulesPrototype Rules => _rules ??= Proto.TryIndex<SwimRulesPrototype>(SwimRulesPrototype.DefaultId) ?? new SwimRulesPrototype();

    /// <summary>One step of a body that swims. False when it can stand or is out of the water, so that it walks or falls.</summary>
    public bool Step(Entity body, ref CombatMovementComponent move, ref TransformComponent transform, Vector3 up, float dt)
    {
        if (!_sea.Any) return false;
        // Fast reject on dry land using cheap still-sea height before evaluating FFT ocean waves!
        if (_sea.Into(transform.Position, false) is not { } still)
        {
            if (move.Mode == MovementMode.Swim) move.Mode = MovementMode.Airborne;
            return false;
        }
        if (move.Grounded && -still.Over <= Rules.Start) return false;
        if (move.Mode != MovementMode.Swim && still.Over > 6f) return false;
        if (_sea.Into(transform.Position, true) is not { } sea || !Swims(move, transform.Position, sea, up, still))
        {
            if (move.Mode == MovementMode.Swim) move.Mode = MovementMode.Airborne;
            return false;
        }
        if (move.Mode != MovementMode.Swim) Enter(ref move);
        MovementManeuvers.StepCrouch(ref move, default, dt);

        var (rules, intent) = (Rules, move.Intent);
        float deep = -sea.Over - rules.Rest;
        bool under = deep > rules.Under;
        // Through the water, which takes it along.
        Vector3 speed = move.Velocity + move.PendingHitVelocity - sea.Speed;
        move.PendingHitVelocity = Vector3.Zero;
        speed /= 1f + rules.Drag * speed.Length() * dt;

        bool sinking = body.Has<SwimmingComponent>() && body.Get<SwimmingComponent>().Sinking;
        if (sinking) intent = default; // it only flails
        Vector3 wish = Wish(body, intent.Move, move.Yaw, up, under, out bool aside);
        float effort = NerveComponent.MoveScaleOf(body) * Math.Clamp(move.SpeedFactor, 0.05f, 1f) * (intent.Run ? rules.Hurry : 1f);
        Vector3 wanted = wish * ((aside ? rules.Side : rules.Breast) * effort);
        bool dives = intent.Duck || intent.Roll;
        if (body.Has<SwimmingComponent>())
            body.Get<SwimmingComponent>().Effort = sinking ? rules.SinkEffort : wish == Vector3.Zero && !dives ? 0f : rules.StrokeEffort * (intent.Run ? rules.Hurry : 1f);
        if (sinking) wanted = -up * rules.Sink;
        else if (dives) wanted -= up * (rules.Dive * effort);
        // Whoever isn't diving comes up, and stays there.
        else if (!under || Vector3.Dot(wish, up) == 0f) wanted += up * MathF.Min(deep * rules.Settle, rules.Rise);
        // As at the surface nothing holds it up any higher.
        if (deep < 0f && Vector3.Dot(wanted, up) is > 0f and var rises) wanted -= up * rises;
        Vector3 change = wanted - speed;
        float most = rules.Stroke * dt;
        speed += change.Length() > most ? Vector3.Normalize(change) * most : change;
        if (intent.Jump)
        {
            float kick = under ? rules.Dive * effort : rules.Leap;
            speed += up * MathF.Max(0f, kick - Vector3.Dot(speed, up));
        }

        Vector3 velocity = Bump(transform.Position, up, speed + sea.Speed, dt, out float lift);
        transform.Position += (velocity * dt + up * lift).ToDouble();
        Face(body, ref move, up, wish, aside, dt);
        transform.Rotation = CombatMovementSystem.Orientation(up, move.Yaw);
        move.Velocity = velocity;
        move.Intent.Jump = false;
        // Out of the water it flies on.
        if (intent.Jump && !under) move.Mode = MovementMode.Airborne;
        return true;
    }

    /// <summary>Whether the water is deep enough there. A body that walks goes by the still sea, or every wave would lift it off its feet.</summary>
    private bool Swims(in CombatMovementComponent move, in Vector3D<double> feet, in SeaPoint sea, Vector3 up, in SeaPoint still)
    {
        var rules = Rules;
        if (move.Mode == MovementMode.Swim)
            return -sea.Over > rules.Leave && !(-still.Over < rules.Stop && Core.WorldQuery.RaycastWorld(feet + (up * rules.Stop).ToDouble(), -up, rules.Stop + 0.1f, out _));
        if (move.Grounded) return -still.Over > rules.Start;
        return move.Mode is MovementMode.Airborne or MovementMode.Lane or MovementMode.Free or MovementMode.Float && -sea.Over > rules.Start && Vector3.Dot(move.Velocity - sea.Speed, up) < Leaving;
    }

    /// <summary>How deep the feet are under the sea without its waves (m).</summary>
    private float Still(in Vector3D<double> feet) => _sea.Into(feet, false) is { } still ? -still.Over : 0f;

    private static void Enter(ref CombatMovementComponent move)
    {
        move.Mode = MovementMode.Swim;
        move.Grounded = false;
        move.Maneuver = Maneuver.None;
        move.FallTime = 0f;
        MovementManeuvers.DropGetUp(ref move);
        move.SquaredUp = move.HasGroundPush = move.HoldFacing = false;
        move.Tilt = Vector2.Zero;
    }

    /// <summary>The way the keys say to swim (at most 1 long): level at the surface, and the way one looks under it.</summary>
    private Vector3 Wish(Entity body, Vector2 keys, float facing, Vector3 up, bool under, out bool aside)
    {
        aside = MathF.Abs(keys.X) > Rules.Aside * MathF.Abs(keys.Y);
        if (keys.LengthSquared() < 0.01f) { aside = false; return Vector3.Zero; }
        bool looks = body.Has<AimComponent>() && body.Get<AimComponent>().Initialized;
        var (yaw, pitch) = looks ? (body.Get<AimComponent>().Yaw, body.Get<AimComponent>().Pitch) : (facing, 0f);
        Vector3 level = CombatMovementSystem.Forward(up, yaw), right = Vector3.Normalize(Vector3.Cross(level, up));
        if (!under && pitch > -Rules.DiveLook * Degrees) pitch = 0f;
        Vector3 wish = (level * MathF.Cos(pitch) + up * MathF.Sin(pitch)) * keys.Y + right * keys.X;
        return wish.LengthSquared() > 1f ? Vector3.Normalize(wish) : wish;
    }

    /// <summary>Turns the way it swims. On its side it looks ahead instead, and goes sideways.</summary>
    private void Face(Entity body, ref CombatMovementComponent move, Vector3 up, Vector3 wish, bool aside, float dt)
    {
        Vector3 level = wish - up * Vector3.Dot(wish, up);
        if (level.LengthSquared() < 0.01f) return;
        float to = !aside ? CombatMovementSystem.YawOf(up, level)
            : body.Has<AimComponent>() && body.Get<AimComponent>() is { Initialized: true } aim ? aim.Yaw : move.Yaw;
        float most = Rules.Turn * Degrees * dt;
        move.Yaw = LaneMath.WrapAngle(move.Yaw + Math.Clamp(LaneMath.WrapAngle(to - move.Yaw), -most, most));
    }

    /// <summary>What is left of a speed at what is solid. <paramref name="lift"/> is how far the feet are in the ground (m).</summary>
    private Vector3 Bump(in Vector3D<double> feet, Vector3 up, Vector3 velocity, float dt, out float lift)
    {
        var rules = Rules;
        foreach (float along in (ReadOnlySpan<float>)[rules.Radius, rules.Head * 0.5f, rules.Head])
        {
            float speed = velocity.Length();
            if (speed < 1e-4f) break;
            if (Core.WorldQuery.RaycastWorld(feet + (up * along).ToDouble(), velocity / speed, speed * dt + rules.Radius, out var wall))
                velocity -= wall.Normal * MathF.Min(0f, Vector3.Dot(velocity, wall.Normal));
        }
        lift = 0f;
        float middle = rules.Head * 0.5f;
        if (Core.WorldQuery.RaycastWorld(feet + (up * middle).ToDouble(), -up, middle, out var ground))
        {
            lift = middle - ground.Distance;
            velocity -= up * MathF.Min(0f, Vector3.Dot(velocity, up));
        }
        return velocity;
    }
}
