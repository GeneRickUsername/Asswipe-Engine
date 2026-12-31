using System.Numerics;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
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
        // Preserve actual entry speed so slow walk launches steep & upward while sprint launches flat & forward!
        move.RollSpeed = Math.Clamp(MathF.Max(currentSpeed, 1.4f), 1.4f, move.RollMaxSpeed * 2.2f);
        move.RollDuration = TurnDuration(in move, MathF.Max(move.RollSpeed, move.RollMinSpeed));
        move.RollContinued = false;
        move.RollHeld = true;
        move.RollContinues = true;
        move.RollFromCrouch = fromCrouch;
        // Start in WalkDrive: feet stay actively walking/driving along travel direction until speed & push-off
        // launch the character into the forward DiveLeap -> HandCatch -> Shoulder/Feet Roll!
        move.RollStyle = RollStyle.WalkDrive;
        move.RollSubPhase = 0f;
        move.HandPushStartAngle = 0f;
        move.RollLaunchPending = true;
        Vector3 d = move.ManeuverDirection;
        // +X is the body's left: heading 0 = forward over the head, +pi/2 = to the left.
        move.RollHeading = MathF.Atan2(Vector3.Dot(d, -right), Vector3.Dot(d, forward));
        move.EvadeTime = MathF.Max(move.EvadeTime, 0.35f);
    }

    /// <summary>
    /// Integrates physical forces onto a rolling / dive-leaping character's horizontal velocity:
    /// WalkDrive (feet keep walking/accelerating to leap speed) -> DiveLeap (ballistic leap forward) ->
    /// HandCatch (eccentric arm absorption) -> Tucked (shoulder/feet roll with live 360° steering) ->
    /// HandPushLeap (gymnast blocking push-off leap if getting up while upside down!).
    /// </summary>
    public static Vector3 ApplyRollForces(
        ref CombatMovementComponent move,
        in MovementIntent intent,
        Vector3 up,
        Vector3 groundNormal,
        Vector3 wish,
        Vector3 externalAccel,
        float dt,
        ref Vector3 hVel,
        ProceduralMotionConfigComponent? config = null)
    {
        var cfg = config ?? ProceduralMotionConfigComponent.Default;
        move.RollHeld = intent.Roll || (move.RollFromCrouch && intent.Duck);

        // 1. Gravity projected onto the ground slope (tangential acceleration g_t = g - (g·n)n).
        Vector3 n = groundNormal.LengthSquared() > 0.25f ? Vector3.Normalize(groundNormal) : up;
        Vector3 gravity = -up * (move.Gravity * move.Weight);
        Vector3 slopeTangent = gravity - n * Vector3.Dot(gravity, n);
        Vector3 slopeAccel = (slopeTangent - up * Vector3.Dot(slopeTangent, up)) * 0.85f;

        // 2. WalkDrive: feet keep walking/driving forward along the locked direction through a crisp gather stride,
        //    preserving true slow-vs-fast approach speed so low speed launches steeper UP and high speed launches flatter FORWARD!
        if (move.RollStyle == RollStyle.WalkDrive)
        {
            float minLeapSpd = MathF.Max(1.4f, cfg.DiveLeapMinSpeed);
            float maxDriveT = MathF.Max(0.06f, cfg.WalkDriveMaxTime);
            move.RollSubPhase = MathF.Min(1f, move.RollSubPhase + dt / maxDriveT);

            Vector3 driveDir = wish.LengthSquared() > 0.04f ? Vector3.Normalize(wish)
                : (move.ManeuverDirection.LengthSquared() > 1e-4f ? Vector3.Normalize(move.ManeuverDirection)
                : (hVel.LengthSquared() > 1e-4f ? Vector3.Normalize(hVel) : Vector3.UnitZ));
            move.ManeuverDirection = driveDir;

            float spd = hVel.Length();
            // Only gently bring a dead-stop up to a minimal walk push-off; preserve slow walk vs jog vs sprint speed differences!
            float floorWalkSpd = minLeapSpd * 0.72f;
            if (spd < floorWalkSpd)
                hVel = driveDir * MathF.Min(floorWalkSpd, spd + 7.5f * dt);
            else
                hVel = driveDir * spd;

            // Launch into DiveLeap quickly at high speed (after brief gather) or once gather stride finishes at low speed!
            float fastRatio = Math.Clamp((hVel.Length() - floorWalkSpd) / MathF.Max(1.5f, move.RunSpeed - floorWalkSpd), 0f, 1f);
            float launchGate = float.Lerp(0.85f, 0.20f, fastRatio);
            bool readyToLeap = (hVel.Length() >= minLeapSpd && move.RollSubPhase >= launchGate) || move.RollSubPhase >= 1f;
            if (readyToLeap)
            {
                move.RollStyle = RollStyle.DiveLeap;
                move.RollSubPhase = 0f;
                if (move.RollLaunchPending)
                {
                    move.RollLaunchPending = false;
                    float cfgBoost = Math.Clamp(cfg.DiveLeapSpeedBoost, 0.9f, 1.8f);
                    // Low speed directs more impulse UP (less horizontal boost); high speed directs more impulse FORWARD!
                    float boost = float.Lerp(1.04f, cfgBoost, fastRatio);
                    float launchSpd = MathF.Max(hVel.Length() * boost, floorWalkSpd + 0.15f);
                    hVel = driveDir * MathF.Min(launchSpd, move.RollMaxSpeed * 2.2f);
                }
            }
            return slopeAccel;
        }

        // 3. DiveLeap & HandPushLeap: ground push-off transfers force into speed-angled airborne carry.
        if (move.RollStyle is RollStyle.DiveLeap or RollStyle.HandPushLeap)
        {
            hVel += externalAccel * dt;
            return slopeAccel;
        }

        // 4. HandCatch: eccentric arm cushioning redirects linear travel smoothly into the shoulder roll (mild friction).
        if (move.RollStyle == RollStyle.HandCatch)
        {
            hVel += (slopeAccel + externalAccel) * dt;
            float spd = hVel.Length();
            if (spd > 1e-4f)
            {
                float newSpd = MathF.Max(move.RollMinSpeed * 0.7f, spd - move.RollFriction * 0.5f * dt);
                hVel *= newSpd / spd;
            }
            return slopeAccel;
        }

        // 5. Tucked shoulder/feet roll: smooth live directional steering while Ctrl is held so the player can
        //    continuously morph between forward diagonal parkour roll <-> horizontal arm-wrap <-> backward roll!
        if (move.RollStyle == RollStyle.Tucked && move.RollHeld && wish.LengthSquared() > 0.04f)
        {
            Vector3 wantDir = Vector3.Normalize(wish);
            Vector3 curDir = hVel.LengthSquared() > 0.04f ? Vector3.Normalize(hVel) : move.ManeuverDirection;
            if (curDir.LengthSquared() > 0.25f)
            {
                float steerRate = MathF.Max(0.5f, cfg.RollSteerRate);
                float steerT = 1f - MathF.Exp(-steerRate * dt);
                Vector3 blended = Vector3.Lerp(curDir, wantDir, steerT);
                if (blended.LengthSquared() > 1e-4f)
                {
                    blended = Vector3.Normalize(blended);
                    float spdNow = hVel.Length();
                    hVel = blended * MathF.Max(spdNow, MathF.Min(move.RollMinSpeed, spdNow + 2.5f * dt));
                    move.ManeuverDirection = blended;
                }
            }
            hVel += (slopeAccel + externalAccel) * dt;
        }
        else
        {
            Vector3 pushAccel = wish.LengthSquared() > 0.01f ? Vector3.Normalize(wish) * 2.2f : Vector3.Zero;
            hVel += (slopeAccel + externalAccel + pushAccel) * dt;
        }

        // 6. Rolling ground friction opposing current velocity.
        float speed = hVel.Length();
        if (speed > 1e-4f)
        {
            float friction = MathF.Max(0f, move.RollFriction);
            float newSpeed = MathF.Max(0f, speed - friction * dt);
            hVel *= newSpeed / speed;
            speed = newSpeed;
        }

        float maxSpeed = MathF.Max(move.RollMaxSpeed * 2.2f, 14f);
        if (speed > maxSpeed) hVel *= maxSpeed / speed;

        return slopeAccel;
    }

    /// <summary>
    /// Advances the Parkour Dive-Leap -> Hand-Catch -> Shoulder/Feet Roll -> Gymnast Hand-Push Exit state machine
    /// from post-collision velocity and live <see cref="ProceduralMotionConfigComponent"/> parameters.
    /// </summary>
    public static void AdvanceRollFromVelocity(
        ref CombatMovementComponent move,
        Vector3 hVel,
        Vector3 slopeAccel,
        Vector3 forward,
        Vector3 right,
        float dt,
        ProceduralMotionConfigComponent? config = null)
    {
        var cfg = config ?? ProceduralMotionConfigComponent.Default;
        float speed = hVel.Length();
        move.RollSpeed = speed;
        float radius = MathF.Max(0.25f, move.RollRadius);
        float refLow = MathF.Max(1.2f, cfg.DiveLeapMinSpeed * 0.72f);
        float refHigh = MathF.Max(refLow + 2.0f, MathF.Max(move.RunSpeed * 1.15f, 6.5f));
        float speedRatio = Math.Clamp((speed - refLow) / (refHigh - refLow), 0f, 1f);
        float angleStrength = Math.Clamp(cfg.SpeedAngleStrength >= 0f ? cfg.SpeedAngleStrength : 1f, 0f, 2f);
        // Low speed enters steeper from above (~48 deg); high speed darts in flatter & further forward (~74 deg)!
        float divePitch = Math.Clamp(cfg.DiveLeapPitchDeg + (speedRatio - 0.42f) * 26f * angleStrength, 30f, 82f);

        // Phase 1: WalkDrive — feet keep walking along ground, RollAngle stays 0 until DiveLeap launches!
        if (move.RollStyle == RollStyle.WalkDrive)
        {
            if (move.ManeuverDirection.LengthSquared() > 1e-4f)
            {
                Vector3 d = Vector3.Normalize(move.ManeuverDirection);
                move.RollHeading = MathF.Atan2(Vector3.Dot(d, -right), Vector3.Dot(d, forward));
            }
            move.RollAngle = 0f;
            move.RollPhase = 0f;
            move.RollContinues = move.RollHeld;
            return;
        }

        // Phase 2: DiveLeap — ground-locked leg extension push-off -> speed-angled ballistic flight (0 -> divePitch)
        if (move.RollStyle == RollStyle.DiveLeap)
        {
            float baseDur = MathF.Max(0.08f, cfg.DiveLeapDuration);
            // Low speed has more upward hang time; high speed darts crisply into the catch!
            float dur = baseDur * Math.Clamp(1.18f - 0.36f * speedRatio * angleStrength, 0.62f, 1.45f);
            move.RollSubPhase += dt / dur;
            if (move.RollSubPhase >= 1f)
            {
                move.RollStyle = RollStyle.HandCatch;
                move.RollSubPhase = 0f;
                move.RollAngle = divePitch;
            }
            else
            {
                float u = move.RollSubPhase;
                move.RollAngle = divePitch * (u * u * (3f - 2f * u));
            }
            move.RollPhase = Math.Clamp(move.RollAngle / 360f, 0f, 1f);
            move.RollContinues = move.RollHeld;
            return;
        }

        // Phase 3: HandCatch — ground-locked hands & eccentric arm cushioning into diagonal shoulder contact (divePitch -> 125 deg)
        if (move.RollStyle == RollStyle.HandCatch)
        {
            float baseDur = MathF.Max(0.06f, cfg.HandCatchDuration);
            float dur = baseDur * Math.Clamp(1.24f - 0.46f * speedRatio * angleStrength, 0.56f, 1.42f);
            move.RollSubPhase += dt / dur;
            if (move.RollSubPhase >= 1f)
            {
                move.RollStyle = RollStyle.Tucked;
                move.RollSubPhase = 0f;
                move.RollAngle = 125f;
            }
            else
            {
                float u = move.RollSubPhase;
                move.RollAngle = float.Lerp(divePitch, 125f, u * u * (3f - 2f * u));
            }
            move.RollPhase = Math.Clamp(move.RollAngle / 360f, 0f, 1f);
            move.RollContinues = move.RollHeld;
            return;
        }

        // Phase 5: HandPushLeap — ground-locked arm push-off extension -> speed-angled gymnast flight to land on both feet!
        if (move.RollStyle == RollStyle.HandPushLeap)
        {
            float baseBlock = MathF.Max(0.06f, cfg.HandPushBlockDuration);
            float baseFlight = MathF.Max(0.14f, cfg.HandPushFlightDuration);
            float blockDur = baseBlock * Math.Clamp(1.16f - 0.30f * speedRatio * angleStrength, 0.68f, 1.38f);
            float flightDur = baseFlight * Math.Clamp(1.20f - 0.34f * speedRatio * angleStrength, 0.66f, 1.42f);
            float totalDur = blockDur + flightDur;
            move.RollSubPhase += dt / totalDur;
            if (move.RollSubPhase >= 1f)
            {
                move.RollAngle = 360f;
                move.RollPhase = 1f;
                move.RollStyle = RollStyle.None;
                move.RollSubPhase = 0f;
                EndManeuver(ref move);
                move.CrouchVelocity = MathF.Max(move.CrouchVelocity, 1.8f); // crisp athletic landing knee absorb
                return;
            }

            float blockFrac = blockDur / totalDur;
            float u = move.RollSubPhase;
            float startAng = Math.Clamp(move.HandPushStartAngle, 80f, 240f);
            if (u <= blockFrac)
            {
                float bt = u / MathF.Max(1e-3f, blockFrac);
                move.RollAngle = float.Lerp(startAng, MathF.Max(startAng + 22f, 185f), bt * bt * (3f - 2f * bt));
            }
            else
            {
                float ft = (u - blockFrac) / MathF.Max(1e-3f, 1f - blockFrac);
                float midAng = MathF.Max(startAng + 22f, 185f);
                move.RollAngle = float.Lerp(midAng, 360f, ft * ft * (3f - 2f * ft));
            }
            move.RollPhase = Math.Clamp(move.RollAngle / 360f, 0f, 1f);
            return;
        }

        // Phase 4: Tucked shoulder-to-hip-to-feet roll!
        // Smoothly track live heading while steering so forward/diagonal/horizontal/backward configurations morph smoothly!
        if (speed > 0.25f && move.RollStyle == RollStyle.Tucked)
        {
            Vector3 dir = hVel / speed;
            move.ManeuverDirection = dir;
            float targetHeading = MathF.Atan2(Vector3.Dot(dir, -right), Vector3.Dot(dir, forward));
            float diff = LaneMath.WrapAngle(targetHeading - move.RollHeading);
            move.RollHeading = LaneMath.WrapAngle(move.RollHeading + diff * (1f - MathF.Exp(-8.5f * dt)));
        }

        // Smart Exit when player gets up / releases Ctrl while upside down (85..235 deg):
        // instead of standing up awkwardly through the floor, fire the Gymnast Hand-Push Leap off the hands!
        if (move.RollStyle == RollStyle.Tucked && !move.RollHeld && move.RollAngle > 85f && move.RollAngle < 235f && (move.RollContinued || move.RollAngle > 135f))
        {
            move.RollStyle = RollStyle.HandPushLeap;
            move.HandPushStartAngle = move.RollAngle;
            move.RollSubPhase = 0f;
            move.RollContinues = false;
            return;
        }

        float slopeAlong = speed > 0.1f ? Vector3.Dot(slopeAccel, hVel / speed) : slopeAccel.Length();
        move.RollContinues = move.RollHeld && move.RollStyle == RollStyle.Tucked && (speed >= 1.2f || slopeAlong >= 0.8f);

        float deltaDeg = (MathF.Max(speed, move.RollContinues ? speed : 2.6f) / radius) * (180f / MathF.PI) * dt;

        // Anti-stall self-righting for a stalled tucked roll
        if (move.RollStyle == RollStyle.Tucked && speed < 0.45f && slopeAccel.LengthSquared() < 1.0f)
        {
            float selfRight = 220f * dt;
            if (move.RollAngle < 180f && !move.RollContinued)
            {
                move.RollAngle -= selfRight;
                if (move.RollAngle <= 0f)
                {
                    move.RollAngle = 0f;
                    move.RollPhase = 0f;
                    move.RollStyle = RollStyle.None;
                    EndManeuver(ref move);
                    move.CrouchHold = MathF.Max(move.CrouchHold, 0.12f);
                    return;
                }
            }
            else
            {
                move.RollAngle += MathF.Max(deltaDeg, selfRight);
            }
        }
        else
        {
            move.RollAngle += deltaDeg;
        }

        // Complete revolution(s)
        if (move.RollAngle >= 360f)
        {
            if (move.RollContinues)
            {
                move.RollAngle %= 360f;
                move.RollContinued = true;
            }
            else
            {
                move.RollAngle = 360f;
                move.RollPhase = 1f;
                move.RollStyle = RollStyle.None;
                EndManeuver(ref move);
                move.CrouchVelocity = MathF.Max(move.CrouchVelocity, 2.0f + MathF.Min(speed, 8f) * 0.22f);
                if (move.RollHeld) move.CrouchHold = MathF.Max(move.CrouchHold, 0.12f);
                return;
            }
        }

        move.RollPhase = Math.Clamp(move.RollAngle / 360f, 0f, 1f);
        move.RollDuration = TurnDuration(in move, MathF.Max(speed, 1.0f));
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
        if (move.RollPhase >= 1f)
        {
            move.RollAngle = 360f;
            EndManeuver(ref move);
            // Springy Overgrowth uncoil: push into the crouch spring so the legs compress and pop cleanly back into run.
            move.CrouchVelocity = MathF.Max(move.CrouchVelocity, 3.2f);
        }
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

    /// <summary>One turn's length (s) at <paramref name="speed"/>: speed / radius like a ball, at least a brisk ~0.47 s turn.</summary>
    public static float TurnDuration(in CombatMovementComponent move, float speed) =>
        360f / MathF.Max(speed / MathF.Max(0.1f, move.RollRadius) * (180f / MathF.PI), 760f);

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
    /// Rolled off an edge: the ground roll becomes an air roll (the flip) at the same angle and angular speed,
    /// so a fast downhill roll spins faster off a ledge than a slow roll.
    /// </summary>
    public static void RollOffLedge(ref CombatMovementComponent move)
    {
        float angle = Math.Clamp(move.RollAngle, 0f, 360f);
        move.Maneuver = Maneuver.AirFlip;
        move.FlipFromRoll = true;
        move.RollContinues = false;
        move.RollDuration = TurnDuration(in move, MathF.Max(move.RollSpeed, move.RollMinSpeed));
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

    /// <summary>Starts a whole-body posture transition (Stand/Crouch &lt;-&gt; Prone/Supine crawl, roll-over, or ragdoll get-up).</summary>
    public static void StartPostureTransition(ref CombatMovementComponent move, PostureTransition transition, float mirror = 1f, bool endInCrouch = false)
    {
        move.PostureTransition = transition;
        move.PosturePhase = 0f;
        move.PostureMirror = mirror < 0f ? -1f : 1f;
        move.PostureEndInCrouch = endInCrouch;
        if (transition is PostureTransition.StandToProne or PostureTransition.StandToSupine)
        {
            move.CrawlHeld = true;
            move.CrawlSupine = transition == PostureTransition.StandToSupine;
            move.Mode = MovementMode.Crawl;
        }
        else if (transition is PostureTransition.ProneToSupine or PostureTransition.SupineToProne)
        {
            move.CrawlHeld = true;
            move.CrawlSupine = transition == PostureTransition.ProneToSupine;
            move.Mode = MovementMode.Crawl;
        }
    }

    /// <summary>Returns the duration (s) of <paramref name="transition"/> from <paramref name="config"/>.</summary>
    public static float PostureTransitionDuration(PostureTransition transition, ProceduralMotionConfigComponent? config = null)
    {
        var cfg = config ?? ProceduralMotionConfigComponent.Default;
        return transition switch
        {
            PostureTransition.StandToProne => MathF.Max(0.25f, cfg.CrawlDropDuration > 0.05f ? cfg.CrawlDropDuration : 0.62f),
            PostureTransition.StandToSupine => MathF.Max(0.28f, (cfg.CrawlDropDuration > 0.05f ? cfg.CrawlDropDuration : 0.62f) * 1.08f),
            PostureTransition.ProneToStand => MathF.Max(0.30f, cfg.RightingProneDuration > 0.05f ? cfg.RightingProneDuration : 0.78f),
            PostureTransition.SupineToStand => MathF.Max(0.35f, cfg.RightingSupineDuration > 0.05f ? cfg.RightingSupineDuration : 0.92f),
            PostureTransition.ProneToSupine or PostureTransition.SupineToProne => MathF.Max(0.22f, cfg.CrawlFlipDuration > 0.05f ? cfg.CrawlFlipDuration : 0.56f),
            _ => 0.5f,
        };
    }

    /// <summary>
    /// Back on the feet after a ragdoll, a collapse or a faint: if <paramref name="kind"/> is FaceDown or FaceUp (non-quick),
    /// launches the unified whole-body VanSant righting transition (<see cref="PostureTransition.ProneToStand"/> /
    /// <see cref="PostureTransition.SupineToStand"/>); quick pop-ups spring straight up through the crouch spring.
    /// </summary>
    public static void BeginGetUp(ref CombatMovementComponent move, bool quick, float settle = 0f, GetUpKind kind = GetUpKind.None)
    {
        move.Maneuver = Maneuver.None;
        move.Velocity = Vector3.Zero;
        move.Crouch = 1f; move.CrouchVelocity = 0f; move.LandingPending = 0f;
        move.GetUpKind = quick ? GetUpKind.None : kind;
        move.GetUpTime = 0f;
        move.CarryFlight = false;
        move.CarryVelocity = Vector3.Zero;

        if (!quick && kind is GetUpKind.FaceDown or GetUpKind.FaceUp)
        {
            // Unified whole-body procedural righting owns the rise — no conflicting CrouchHold / GetUpSpringKick double-timer!
            StartPostureTransition(
                ref move,
                kind == GetUpKind.FaceUp ? PostureTransition.SupineToStand : PostureTransition.ProneToStand,
                mirror: 1f,
                endInCrouch: false);
            move.CrouchHold = 0f;
            move.GetUpSpring = false;
            return;
        }

        move.PostureTransition = PostureTransition.None;
        move.PosturePhase = 0f;
        move.CrouchHold = quick ? 0f : MathF.Max(0f, settle) + 0.25f;
        move.GetUpSpring = !quick;
        move.CarryFlight = false;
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
        if (move.PostureTransition is PostureTransition.ProneToStand or PostureTransition.SupineToStand)
        {
            move.PostureTransition = PostureTransition.None;
            move.PosturePhase = 0f;
        }
    }
}
