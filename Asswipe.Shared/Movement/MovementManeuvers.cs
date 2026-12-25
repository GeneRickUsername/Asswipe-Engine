using System.Numerics;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Movement;

/// <summary>
/// The body maneuvers as pure functions on <see cref="CombatMovementComponent"/>: impulses, ball rolls and the turn and roll
/// and flip curves, leaps and flips (<see cref="StartManeuver"/>, <see cref="StepManeuver"/>), the crouch spring and the
/// get-up that starts it (<see cref="BeginGetUp"/>). CombatMovementSystem calls these in its update; the animation and AI
/// systems and the tests use them to read where a maneuver is. The speeds, timings and spring values are on the component.
/// </summary>
public static class MovementManeuvers
{
    /// <summary>Adds an impulse (N s) to the velocity: dv = J / m, split into the ground part and the up part.</summary>
    public static void AddImpulse(in CombatMovementComponent move, ref Vector3 hVel, ref float vUp, Vector3 up, Vector3 impulse)
    {
        Vector3 dv = impulse / MathF.Max(1f, move.Mass);
        float dUp = Vector3.Dot(dv, up);
        vUp = MathF.Max(vUp, 0f) + dUp; // a take-off from the ground: falling speed is not carried into it
        hVel += dv - up * dUp;
    }

    /// <summary>Starts a ball roll in <paramref name="direction"/> at the current speed (at least the slowest roll).</summary>
    public static void StartRoll(ref CombatMovementComponent move, Vector3 direction, float currentSpeed, Vector3 forward, Vector3 right, bool fromCrouch)
    {
        StartManeuver(ref move, Maneuver.Roll, direction, 0f, 0f);
        move.ManeuverLength = 0f; // open-ended: ends when released at an upright angle
        move.RollAngle = 0f;
        move.RollPhase = 0f;
        move.RollSpeed = Math.Clamp(currentSpeed, move.RollMinSpeed, move.RollMaxSpeed);
        // One turn, Overgrowth-style: speed / radius like a ball, but at least a brisk ~0.55 s turn at the slowest roll.
        float turnRate = MathF.Max(move.RollSpeed / MathF.Max(0.1f, move.RollRadius) * (180f / MathF.PI), 650f);
        move.RollDuration = 360f / turnRate;
        move.RollContinued = false;
        move.RollHeld = true;
        move.RollContinues = WillContinue(ref move);
        move.RollFromCrouch = fromCrouch;
        Vector3 d = move.ManeuverDirection;
        // +X is the body's left: heading 0 = forward over the head, +pi/2 = to the left.
        move.RollHeading = MathF.Atan2(Vector3.Dot(d, -right), Vector3.Dot(d, forward));
        move.EvadeTime = MathF.Max(move.EvadeTime, 0.35f);
    }

    /// <summary>
    /// One step of a ground roll: one turn over <see cref="CombatMovementComponent.RollDuration"/>, eased in and out
    /// (<see cref="CombatMovementComponent.RollEase"/>). Returns the ground speed: the roll speed bleeding toward the
    /// slowest roll, easing to <paramref name="exitSpeed"/> over the last third so the roll hands over without a jolt.
    /// </summary>
    public static float StepRoll(ref CombatMovementComponent move, in MovementIntent intent, float exitSpeed, float dt)
    {
        // Held Ctrl (or crouch, for a crouched side roll) means "come out crouched" (the crouch spring reads the held key).
        move.RollHeld = intent.Roll || (move.RollFromCrouch && intent.Duck);
        move.RollSpeed = MathF.Max(move.RollMinSpeed, move.RollSpeed - move.RollFriction * dt);
        if (move.RollDuration <= 1e-3f) move.RollDuration = 360f / 650f;
        float raw = move.RollPhase + dt / move.RollDuration;
        if (move.RollContinues && raw >= 1f && !move.RollHeld)
        {
            // Let go: the roll stops the moment the body is upright again and comes out in the crouch (the spring,
            // tucked low through the roll, stands it up from there).
            move.RollAngle = 360f;
            EndManeuver(ref move);
            move.CrouchHold = MathF.Max(move.CrouchHold, 0.12f);
            return move.RollSpeed + (MathF.Max(0f, exitSpeed) - move.RollSpeed) * 0.5f;
        }
        if (move.RollContinues && raw >= 1f)
        {
            // Still fast: no slowing for a get-up; the next turn starts where this one ends (the time left over this
            // step carries into it), at the speed the roll has now. A whole turn on is the same orientation.
            float left = (raw - 1f) * move.RollDuration;
            move.RollContinued = true;
            move.RollDuration = TurnDuration(in move, move.RollSpeed);
            move.RollContinues = WillContinue(ref move);
            raw = left / move.RollDuration;
        }
        move.RollPhase = MathF.Min(1f, raw);
        move.RollAngle = 360f * TurnCurve(move.RollPhase, move.RollEase, move.RollContinued, move.RollContinues, move.RollEndSlope);
        if (move.RollContinues) return move.RollSpeed;
        float outT = Math.Clamp((move.RollPhase - 0.66f) / 0.34f, 0f, 1f);
        float speed = move.RollSpeed + (MathF.Max(0f, exitSpeed) - move.RollSpeed) * (outT * outT * (3f - 2f * outT));
        if (move.RollPhase >= 1f) { move.RollAngle = 360f; EndManeuver(ref move); }
        return speed;
    }

    /// <summary>Whether the roll will still be at least <see cref="CombatMovementComponent.RollContinueSpeed"/> after this turn.</summary>
    public static bool WillContinue(ref CombatMovementComponent move)
    {
        float endSpeed = MathF.Max(move.RollMinSpeed, move.RollSpeed - move.RollFriction * move.RollDuration);
        move.RollEndSlope = move.RollDuration / TurnDuration(in move, endSpeed);
        // The ground roll lasts only while the roll key is held: held at the start of a turn, another follows it.
        return move.RollHeld;
        /* Speed-based continuation (a fast roll kept turning by itself), switched off:
        return move.RollContinueSpeed > 0f && endSpeed >= move.RollContinueSpeed;
        */
    }

    /// <summary>One turn's length (s) at <paramref name="speed"/>: speed / radius like a ball, at least a brisk ~0.55 s turn.</summary>
    public static float TurnDuration(in CombatMovementComponent move, float speed) =>
        360f / MathF.Max(speed / MathF.Max(0.1f, move.RollRadius) * (180f / MathF.PI), 650f);

    /// <summary>
    /// One turn of a (possibly multi-turn) roll as a cubic Hermite: the end slopes are 1 - ease where the roll starts or
    /// stops and, where it joins another turn, the ratio of the two turns' lengths (<paramref name="joinSlope"/>), so the
    /// turn rate runs on into the next turn: a chain of turns has no stop-and-go between them.
    /// </summary>
    public static float TurnCurve(float u, float ease, bool continuedFrom, bool continuesInto, float joinSlope = 1f)
    {
        u = Math.Clamp(u, 0f, 1f);
        float e = Math.Clamp(ease, 0f, 1f);
        float m0 = continuedFrom ? 1f : 1f - e, m1 = continuesInto ? Math.Clamp(joinSlope, 0.5f, 1.5f) : 1f - e;
        float u2 = u * u, u3 = u2 * u;
        return (u3 - 2f * u2 + u) * m0 + (-2f * u3 + 3f * u2) + (u3 - u2) * m1;
    }

    /// <summary>Ground roll turn curve: linear progress <paramref name="u"/> mixed toward smoothstep by <paramref name="ease"/>.</summary>
    public static float RollCurve(float u, float ease)
    {
        u = Math.Clamp(u, 0f, 1f);
        float smooth = u * u * (3f - 2f * u);
        return u + (smooth - u) * Math.Clamp(ease, 0f, 1f);
    }

    /// <summary>Progress at which <see cref="RollCurve"/> reaches <paramref name="value"/> (it is monotonic: bisection).</summary>
    public static float InverseRollCurve(float value, float ease)
    {
        value = Math.Clamp(value, 0f, 1f);
        float lo = 0f, hi = 1f;
        for (int i = 0; i < 24; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (RollCurve(mid, ease) < value) lo = mid; else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    /// <summary>
    /// Air flip turn curve (0..1 of the turn): a back-ease wind-up (dips below 0 by an amount set by
    /// <paramref name="anticipation"/>) easing into the turn over the first half, then easing out over the second, with the
    /// turn rate continuous where they meet.
    /// </summary>
    public static float FlipCurve(float u, float anticipation)
    {
        u = Math.Clamp(u, 0f, 1f);
        float s = MathF.Max(0f, anticipation);
        if (u < 0.5f)
        {
            float x = 2f * u;
            return 0.5f * x * x * ((s + 1f) * x - s);
        }
        float k = s + 3f; // matches the wind-up's slope at the midpoint
        return 0.5f + 0.5f * (1f - MathF.Pow(1f - (2f * u - 1f), k));
    }

    public static void StartManeuver(ref CombatMovementComponent move, Maneuver kind, Vector3 direction, float distance, float length)
    {
        move.Maneuver = kind;
        move.ManeuverTime = 0f;
        move.ManeuverLength = MathF.Max(0.05f, length);
        move.ManeuverDirection = direction.LengthSquared() > 1e-6f ? Vector3.Normalize(direction) : Vector3.Zero;
        move.ManeuverDistance = distance;
    }

    public static void EndManeuver(ref CombatMovementComponent move)
    {
        move.Maneuver = Maneuver.None;
        move.ManeuverTime = 0f;
        move.DashCooldownLeft = move.DashCooldown;
    }

    /// <summary>Ground speed (m/s) of a leap <paramref name="time"/> seconds in: fast at the start, easing to a stop, covering <paramref name="distance"/> over <paramref name="length"/>.</summary>
    public static float LeapSpeed(float distance, float length, float time)
    {
        if (length <= 1e-3f || time >= length) return 0f;
        return 2f * distance / length * (1f - Math.Clamp(time / length, 0f, 1f));
    }

    public static void StepManeuver(ref CombatMovementComponent move, float dt)
    {
        if (move.Maneuver == Maneuver.None) return;
        move.ManeuverTime += dt;
        // A roll is open-ended (StepRoll ends it); rolling off an edge drops out of it into a fall.
        if (move.Maneuver == Maneuver.Roll) { if (!move.Grounded) RollOffLedge(ref move); return; }
        if (move.Maneuver == Maneuver.Leap)
        {
            // A leap lasts its time, then a short recovery before the next move.
            if (move.ManeuverTime >= move.ManeuverLength) { EndManeuver(ref move); move.DashCooldownLeft = move.LeapRecover; }
            return;
        }
        // The air flip ends after its turn, or becomes a roll on touch-down.
    }

    /// <summary>
    /// Rolled off an edge: the ground roll becomes an air roll (the flip) at the same angle, so the body keeps turning in
    /// the air, finishes the turn and then falls (or lands into a ground roll again if it touches down mid-turn).
    /// </summary>
    public static void RollOffLedge(ref CombatMovementComponent move)
    {
        float angle = Math.Clamp(move.RollAngle, 0f, 360f);
        move.Maneuver = Maneuver.AirFlip;
        move.FlipFromRoll = true;
        move.RollContinues = false;
        move.RollPhase = InverseFlipCurve(angle / 360f, move.FlipAnticipation);
        move.RollAngle = angle;
    }

    /// <summary>Progress at which <see cref="FlipCurve"/> reaches <paramref name="value"/> on its rising part (after the wind-up dip).</summary>
    public static float InverseFlipCurve(float value, float anticipation)
    {
        value = Math.Clamp(value, 0f, 1f);
        // The wind-up's lowest point: d/dx of x^2((s+1)x - s) = 0 at x = 2s / (3(s+1)), u = x / 2.
        float s = MathF.Max(0f, anticipation);
        float lo = s / (3f * (s + 1f)), hi = 1f;
        if (FlipCurve(lo, anticipation) >= value) return lo;
        for (int i = 0; i < 24; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (FlipCurve(mid, anticipation) < value) lo = mid; else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    /// <summary>What a body can still do of what is asked of it, on one leg (a hop, but no run or roll) or without any (it stays low).</summary>
    public static void WithLostLegs(ref MovementIntent intent, in LostLegsComponent lost)
    {
        if (lost.Any < 0.5f) return;
        intent.Run = intent.Roll = false;
        if (lost.Crawl < 0.5f) return;
        intent.Jump = intent.Grip = false;
        intent.Duck = true;
    }

    /// <summary>The crouch spring's target: the held crouch or the height of the work, a ground roll (tucked low), an air flip (half way).</summary>
    public static float CrouchTarget(in CombatMovementComponent move, in MovementIntent intent) => move.Maneuver switch
    {
        Maneuver.Roll => 1f,
        Maneuver.AirFlip => 0.6f,
        _ => MathF.Min(1f, MathF.Max(intent.Stoop, intent.Duck ? 1f : move.SquaredUp ? move.CombatStanceCrouch : 0f) + MathF.Max(0f, move.WoozyCrouch) + MathF.Max(0f, move.BodyCrouch)),
    };

    /// <summary>
    /// The idle <-> crouch spring-damper (Overgrowth): two parameters, stiffness (<see cref="CombatMovementComponent.CrouchFrequency"/>)
    /// and damping, give the easing in and follow-through a hand-made transition would have, for any standing and any
    /// crouching pose (idle, the walk cycles, the crouch walk). Landings are absorbed by the same spring: a landing pushes
    /// it down (<see cref="CombatMovementComponent.LandingPending"/>, spread over a short pulse) and it springs back up, so
    /// there is no landing animation and it works standing or running alike.
    /// </summary>
    public static void StepCrouch(ref CombatMovementComponent move, in MovementIntent intent, float dt)
    {
        if (move.LandingPending > 0f)
        {
            // Spread the landing kick: the share of what is left that this step's slice of the pulse carries.
            float pulse = MathF.Max(0.01f, move.LandingPulseTime);
            float share = move.LandingPending * Math.Clamp(dt / pulse, 0f, 1f) * 1.6f;
            share = MathF.Min(share, move.LandingPending);
            move.CrouchVelocity += share;
            move.LandingPending -= share;
            if (move.LandingPending < 1e-3f) move.LandingPending = 0f;
        }

        float target = CrouchTarget(move, in intent);
        if (move.CrouchHold > 0f)
        {
            move.CrouchHold = MathF.Max(0f, move.CrouchHold - dt);
            target = 1f;
            // A get-up's hold letting go: release the spring with a push up, so the body springs off the crouch to its feet.
            if (move.CrouchHold <= 0f && move.GetUpSpring)
            {
                move.CrouchVelocity = -move.GetUpSpringKick;
                move.GetUpStanding = 0.9f;
                target = CrouchTarget(move, in intent);
            }
        }
        if (move.CrouchHold <= 0f) move.GetUpSpring = false;
        move.CrouchRest = target;
        // Standing up out of a get-up: a softer spring, so the rise has a body's pace and a small bounce at the top.
        float frequency = move.CrouchFrequency;
        if (move.GetUpStanding > 0f)
        {
            move.GetUpStanding = MathF.Max(0f, move.GetUpStanding - dt);
            if (intent.Duck || move.Maneuver != Maneuver.None) move.GetUpStanding = 0f;
            else frequency = MathF.Min(frequency, move.GetUpStandFrequency);
        }
        Asswipe.Shared.Animation.SpringDamper.Step(ref move.Crouch, ref move.CrouchVelocity, target, frequency, move.CrouchDamping, dt);
        move.Crouch = Math.Clamp(move.Crouch, -0.25f, 1.3f);
    }

    /// <summary>
    /// Back on the feet after a ragdoll, a collapse or a faint: the body starts in the crouch (the recovery snapshot blends
    /// the ragdoll's pose into it) and the crouch spring stands it up. It is held crouched for <paramref name="settle"/>
    /// seconds (how long the snapshot takes to blend in) so the stand never stacks on that blend; <paramref name="quick"/>
    /// (the Overgrowth pop-up) stands straight away.
    /// </summary>
    public static void BeginGetUp(ref CombatMovementComponent move, bool quick, float settle = 0f, GetUpKind kind = GetUpKind.None)
    {
        move.Maneuver = Maneuver.None;
        move.Velocity = Vector3.Zero;
        move.Crouch = 1f; move.CrouchVelocity = 0f; move.LandingPending = 0f;
        move.GetUpKind = quick ? GetUpKind.None : kind;
        move.GetUpTime = 0f;
        // Face down or up: lying in that key while the ragdoll blends out, turning up off the floor into the crouch, then
        // the crouch spring stands the body. Without a kind: straight from the ragdoll's snapshot into the crouch.
        // The spring lets go at GetUpSpringAt of the rise (about 80%), so the stand overlaps the end of the turn up into the
        // crouch and the body springs off it instead of stopping in the crouch first.
        move.CrouchHold = quick ? 0f
            : move.GetUpKind != GetUpKind.None ? move.GetUpHold + move.GetUpRise * Math.Clamp(move.GetUpSpringAt, 0f, 1f)
            : MathF.Max(0f, settle) + 0.35f;
        move.GetUpSpring = !quick;
        move.CarryFlight = false;
        move.CarryVelocity = Vector3.Zero;
    }

    /// <summary>
    /// A get-up on the floor (after a quick <see cref="BeginGetUp"/>) that is no more than a crouch: held for <paramref name="hold"/>
    /// seconds while the ragdoll blends out, then up on the crouch's own spring. The keys work all the while, and it keeps the
    /// speed it slid at.
    /// </summary>
    public static void IntoCrouch(ref CombatMovementComponent move, float hold, Vector3 velocity)
    {
        move.CrouchHold = hold;
        move.CarryVelocity = velocity;
    }

    /// <summary>Nothing to stand up on any more: drops a get-up that was going on. The crouch spring lets go by itself.</summary>
    public static void DropGetUp(ref CombatMovementComponent move)
    {
        move.GetUpKind = GetUpKind.None;
        move.GetUpSpring = move.PendingRoll = false;
        move.CrouchHold = move.GetUpStanding = 0f;
    }

    /// <summary>A get-up in mid-air (after <see cref="BeginGetUp"/>): CombatMovementSystem takes the body back flying at
    /// <paramref name="velocity"/> instead of standing still.</summary>
    public static void CarryFlight(ref CombatMovementComponent move, Vector3 velocity)
    {
        move.CarryFlight = true;
        move.CarryVelocity = velocity;
        move.Crouch = 0f;
        move.FallTime = 0f;
        move.PendingRoll = false; // nothing to roll on up here
    }
}
