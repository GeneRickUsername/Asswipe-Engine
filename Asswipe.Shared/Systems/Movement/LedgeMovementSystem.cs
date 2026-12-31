using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;
using Asswipe.Shared.Movement;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// Ledges: finding an edge in front (<see cref="TryLedge"/>, <see cref="TryGripEdge"/>), catching it (<see cref="GrabLedge"/>)
/// and hanging, shimmying, pulling up and letting go (<see cref="StepLedge"/>). CombatMovementSystem decides when a character
/// reaches for an edge and hands the body to this while it hangs or climbs. The probes' sizes and the hang timings are in
/// <see cref="LedgeProbeConfigComponent"/>; the heights are on <see cref="CombatMovementComponent"/>.
/// </summary>
public sealed class LedgeMovementSystem : EntitySystem
{
    [Dependency] private CombatMovementSystem _move = default!;

    private readonly Dictionary<Entity, float> _ledgeCooldowns = new();

    public static LedgeProbeConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<LedgeProbeConfigComponent>() ? e.Get<LedgeProbeConfigComponent>() : new LedgeProbeConfigComponent();

    /// <summary>Whether the hands can't catch a ledge yet (just let go of one).</summary>
    public bool OnCooldown(Entity e) => _ledgeCooldowns.ContainsKey(e);

    /// <summary>Counts the ledge cooldown down.</summary>
    public void TickCooldown(Entity e, float dt)
    {
        if (_ledgeCooldowns.TryGetValue(e, out float lc)) { if (lc - dt <= 0f) _ledgeCooldowns.Remove(e); else _ledgeCooldowns[e] = lc - dt; }
    }

    /// <summary>
    /// Finds a ledge in front: a wall face below its top, a walkable top within <see cref="CombatMovementComponent.LedgeMinHeight"/>
    /// .. <see cref="CombatMovementComponent.LedgeMaxHeight"/> above the feet, and open air just above the lip (not a slot
    /// under an overhang). <paramref name="top"/> is the top's height above the feet, <paramref name="normal"/> the face's
    /// outward normal (horizontal), <paramref name="distance"/> the horizontal distance from the body centre to the face.
    /// </summary>
    public bool TryLedge(Entity entity, Vector3D<double> pos, Vector3 up, Vector3 toward, in CombatMovementComponent move, out float top, out Vector3 normal, out float distance)
    {
        top = 0f; normal = Vector3.Zero; distance = 0f;
        var cfg = Config(entity);
        toward -= up * Vector3.Dot(toward, up);
        if (toward.LengthSquared() < 1e-6f) return false;
        toward = Vector3.Normalize(toward);
        float reach = _move.BodyRadius + cfg.ReachPastBody;

        // The face, a little under the lowest ledge we catch.
        var low = pos + (up * MathF.Max(cfg.FaceProbeMinHeight, move.LedgeMinHeight - cfg.FaceProbeDrop)).ToDouble();
        if (!Core.WorldQuery.RaycastWorld(low, toward, reach, out var face) || MathF.Abs(Vector3.Dot(face.Normal, up)) > cfg.MaxFaceNormalUp) return false;
        Vector3 n = face.Normal - up * Vector3.Dot(face.Normal, up);
        if (n.LengthSquared() < 1e-6f) return false;
        n = Vector3.Normalize(n);
        Vector3 into = -n;
        float inDist = face.Distance * MathF.Max(0.2f, Vector3.Dot(toward, into));

        // Down onto the top just past the face (generous upper reach up to 2.45m so Hail Mary wall-flings & wall-runs catch ledges cleanly!).
        float maxLedgeH = MathF.Max(move.LedgeMaxHeight, 2.45f);
        float above = maxLedgeH + cfg.TopProbeMargin;
        var origin = pos + (up * above + into * (inDist + cfg.TopProbeForward)).ToDouble();
        float span = above - move.LedgeMinHeight + cfg.TopSpanMargin;
        if (!Core.WorldQuery.RaycastWorld(origin, -up, span, out var surface) || Vector3.Dot(surface.Normal, up) < cfg.MinTopNormalUp) return false;
        float h = above - surface.Distance;
        if (h < move.LedgeMinHeight || h > maxLedgeH) return false;

        // The face goes all the way up to the lip (a ray in just under it hits the same wall), and nothing is just above it.
        var lipOrigin = pos + (up * (h - cfg.LipInset)).ToDouble();
        if (!Core.WorldQuery.RaycastWorld(lipOrigin, into, inDist + cfg.LipRayExtra, out var lip) || Vector3.Dot(lip.Normal, n) < cfg.MinLipNormalDot) return false;
        var overOrigin = pos + (up * (h + cfg.HeadroomHeight)).ToDouble();
        if (Core.WorldQuery.RaycastWorld(overOrigin, into, lip.Distance + cfg.LipRayExtra, out _)) return false;
        // Room to stand on top.
        var standOrigin = pos + (up * (h + cfg.StandLift) + into * (lip.Distance + cfg.StandForward)).ToDouble();
        if (Core.WorldQuery.RaycastWorld(standOrigin, up, cfg.StandHeadroom, out _)) return false;

        top = h;
        normal = n;
        distance = lip.Distance;
        return true;
    }

    /// <summary>Catches the ledge: faces it, hangs at <see cref="CombatMovementComponent.HangHeight"/> just off the face. A
    /// low ledge (top well under the hang height) is pulled up onto straight away, from where the body is.</summary>
    /// <summary>Whether the keys ask to go up an edge: forward held, or pushing into the wall.</summary>
    public static bool PushesUp(in MovementIntent intent, Vector3 wish, Vector3 into) =>
        intent.Move.Y > 0.7f || Vector3.Dot(wish, into) > 0.7f; // the keys' push threshold

    public void GrabLedge(Entity entity, ref CombatMovementComponent move, ref Vector3D<double> pos, Vector3 up, float top, Vector3 normal, float distance, bool climbing)
    {
        Vector3 into = -normal;
        Vector3 left = Vector3.Normalize(Vector3.Cross(up, into));
        Vector3 incoming = move.Velocity;
        float intoSpeed = Vector3.Dot(incoming, into);
        float sideSpeed = Vector3.Dot(incoming, left);
        float upSpeed = Vector3.Dot(incoming, up);

        move.WallNormal = normal;
        move.WallIsFront = true;
        move.Yaw = CombatMovementSystem.YawOf(up, into);
        move.Grounded = false;
        move.Maneuver = Maneuver.None;
        move.Crouch = 0f; move.CrouchVelocity = 0f; move.LandingPending = 0f;
        move.LedgeTime = 0f; move.ClimbRise = 0f; move.ClimbForward = 0f;

        // Convert incoming momentum into visible pendulum swing (legs kicking under/away from the ledge) and lateral shimmy carry.
        float catchSwing = Math.Clamp(intoSpeed * 0.42f + MathF.Max(0f, -upSpeed) * 0.25f, -3.5f, 4.5f);
        float sideSwing = Math.Clamp(sideSpeed * 0.38f, -3.5f, 3.5f);
        move.Tilt = new Vector2(Math.Clamp(sideSpeed * 0.04f, -0.35f, 0.35f), Math.Clamp(intoSpeed * 0.05f, -0.35f, 0.45f));
        move.TiltVelocity = new Vector2(sideSwing, catchSwing);
        move.ShimmyVelocity = Math.Clamp(sideSpeed * 0.75f, -move.ShimmySpeed * 1.8f, move.ShimmySpeed * 1.8f);
        move.Velocity = Vector3.Zero;

        var cfg = Config(entity);
        float hangDist = _move.BodyRadius + cfg.HangStandoff;
        // ONLY auto-mantle genuinely waist-low steps (< 1.25m)! Any real wall/roof ledge ALWAYS catches cleanly into LedgeHang
        // so you actually hang on ledges (shimmy, Side/Back Eject, drop, or deliberately clamber up with Space/W!).
        bool lowStepMantle = climbing && top < MathF.Min(1.25f, move.HangHeight - cfg.MantleMargin);
        if (lowStepMantle)
        {
            move.Mode = MovementMode.LedgeClimb;
            move.LedgeHeight = top;
            move.LedgeDistance = distance;
            if (upSpeed > 1.0f)
                move.LedgeTime = Math.Clamp((upSpeed - 1.0f) * 0.05f, 0f, move.ClimbTime * 0.25f);
            return;
        }
        // Catch into true LedgeHang!
        move.Mode = MovementMode.LedgeHang;
        move.LedgeHeight = Math.Clamp(top, move.HangHeight - 0.55f, move.HangHeight + 0.55f);
        move.LedgeDistance = Math.Clamp(distance, hangDist - 0.2f, hangDist + 0.45f);
    }

    /// <summary>
    /// Hanging: shimmy along the edge with the keys (relative to the camera, like walking), climb with Space or by pushing
    /// into the wall, let go with Ctrl/C or by pushing away. Climbing: up first, then over the lip, then standing on top
    /// out of a crouch (the crouch spring takes it from there).
    /// </summary>
    public void StepLedge(Entity entity, ref CombatMovementComponent move, ref TransformComponent transform, Vector3D<double> pos, Vector3 up, Vector3 wish, in MovementIntent intent, float dt)
    {
        var cfg = Config(entity);
        Vector3 n = move.WallNormal, into = -n;
        Vector3 left = Vector3.Normalize(Vector3.Cross(up, into));
        bool hasLoco = entity.Has<ProceduralLocomotionComponent>();
        move.Yaw = CombatMovementSystem.YawOf(up, into);
        move.Grounded = false;
        // Damped pendulum dynamics for the hanging body: bleeds off catch/shimmy momentum visibly via leg/torso swing.
        const float PendulumOmega = 5.6f;
        const float PendulumDamping = 2.6f;
        Vector2 swingAccel = -(PendulumOmega * PendulumOmega) * move.Tilt - PendulumDamping * move.TiltVelocity;
        move.TiltVelocity += swingAccel * dt;
        move.Tilt += move.TiltVelocity * dt;
        move.Tilt = new Vector2(Math.Clamp(move.Tilt.X, -0.75f, 0.75f), Math.Clamp(move.Tilt.Y, -0.65f, 0.85f));
        move.LedgeTime += dt;

        if (move.Mode == MovementMode.LedgeHang)
        {
            float push = Vector3.Dot(wish, into), away = Vector3.Dot(wish, n);
            float sideInput = Vector3.Dot(wish, left);
            if (intent.Jump && move.LedgeTime > cfg.PullUpMinTime)
            {
                // Assassin's Creed Side Eject / Back Eject / Upward Pull-Up!
                if (away > 0.42f || MathF.Abs(sideInput) > 0.48f)
                {
                    Vector3 ejectWish = away > 0.42f ? n : Vector3.Normalize(left * sideInput + n * 0.45f);
                    float outSpd = MathF.Max(4.8f, move.WallJumpOutSpeed);
                    float upSpd = MathF.Max(5.2f, move.WallJumpUpSpeed);
                    if (ParkourScanner.TryFindEjectTarget(Core.WorldQuery, pos, up, ejectWish, n, outSpd, upSpd, move.Gravity * MathF.Max(0.2f, move.Weight), out var ej))
                    {
                        move.Velocity = ej.LaunchVelocity;
                        Vector3 ejH = ej.LaunchVelocity - up * Vector3.Dot(ej.LaunchVelocity, up);
                        if (ejH.LengthSquared() > 0.04f) move.Yaw = CombatMovementSystem.YawOf(up, ejH);
                    }
                    else
                    {
                        move.Velocity = ejectWish * outSpd + up * upSpd;
                        move.Yaw = CombatMovementSystem.YawOf(up, ejectWish);
                    }
                    move.Mode = MovementMode.Airborne;
                    move.JumpPhase = JumpPhase.Ascent;
                    move.JumpPhaseTime = 0f;
                    move.JumpTakeoffSpeed = outSpd;
                    _ledgeCooldowns[entity] = cfg.Cooldown;
                }
                else
                {
                    move.Mode = MovementMode.LedgeClimb;
                    move.LedgeTime = 0f;
                    move.ClimbRise = 0f; move.ClimbForward = 0f;
                    move.ShimmyVelocity = 0f;
                    move.Velocity = Vector3.Zero;
                }
            }
            else if (intent.Duck || (away > 0.7f && move.LedgeTime > cfg.LetGoMinTime))
            {
                // Let go.
                move.Mode = MovementMode.Airborne;
                move.Velocity = n * cfg.LetGoSpeed;
                _ledgeCooldowns[entity] = cfg.Cooldown;
            }
            else if ((intent.Move.Y > 0.7f || push > 0.7f) && move.LedgeTime > cfg.PullUpMinTime) // the pull-up only when moving up
            {
                move.Mode = MovementMode.LedgeClimb;
                move.LedgeTime = 0f;
                move.ClimbRise = 0f; move.ClimbForward = 0f;
                move.ShimmyVelocity = 0f;
                move.Velocity = Vector3.Zero;
            }
            else
            {
                // Shimmy: the hands move along the edge only while the edge goes on that way.
                float target = Vector3.Dot(wish, left) * move.ShimmySpeed;
                if (MathF.Abs(target) > 1e-3f)
                {
                    bool goesOn = TryLedge(entity, pos + (left * (MathF.Sign(target) * cfg.ShimmyLookahead)).ToDouble(), up, into, in move, out float aheadTop, out _, out _);
                    if (!goesOn || MathF.Abs(aheadTop - move.HangHeight) > cfg.ShimmyTolerance) target = 0f;
                }
                float accel = cfg.ShimmyAccel * dt;
                move.ShimmyVelocity += Math.Clamp(target - move.ShimmyVelocity, -accel, accel);
                pos += (left * (move.ShimmyVelocity * dt)).ToDouble();
                move.LedgeTravel += move.ShimmyVelocity * dt;

                // Stay on the edge (it may slope or bend), smoothly pulling the CoM into the hang standoff instead of snapping.
                if (TryLedge(entity, pos, up, into, in move, out float top, out Vector3 normal, out float distance))
                {
                    float hangDist = _move.BodyRadius + cfg.HangStandoff;
                    float settle = 1f - MathF.Exp(-14f * dt);
                    float dy = (top - move.HangHeight) * settle;
                    float dz = (distance - hangDist) * settle;
                    pos += (up * dy + into * dz).ToDouble();
                    move.LedgeHeight = top - dy;
                    move.LedgeDistance = distance - dz;
                    move.WallNormal = normal;
                    move.Velocity = left * move.ShimmyVelocity;
                }
                else
                {
                    move.Mode = MovementMode.Airborne;
                    move.Velocity = Vector3.Zero;
                    _ledgeCooldowns[entity] = cfg.Cooldown;
                }
            }
        }
        else
        {
            // Pull-up: rise to the top, then over the lip (they overlap a little), then stand.
            float t = move.ClimbProgress;
            // The hands stay on the edge while the shoulders come up to it, so the rise is slow enough for the arms to
            // reach down to the edge (about shoulder height when the body starts over it).
            float rise = move.LedgeHeight * SmoothStep(t / cfg.RiseEnd);
            float over = (move.LedgeDistance + _move.BodyRadius + cfg.OverClearance) * SmoothStep((t - cfg.OverStart) / (1f - cfg.OverStart));
            pos += (up * (rise - move.ClimbRise) + into * (over - move.ClimbForward)).ToDouble();
            float dRise = rise - move.ClimbRise;
            move.ClimbRise = rise; move.ClimbForward = over;
            move.Velocity = up * (dRise / MathF.Max(dt, 1e-4f));
            if (t >= 1f)
            {
                move.Mode = MovementMode.Free;
                move.Grounded = true;
                // Carry forward momentum over the lip if pushing forward or vaulting with swing energy.
                float carry = MathF.Max(0f, Vector3.Dot(wish, into)) * move.WalkSpeed * 0.65f + MathF.Max(0f, move.Tilt.Y) * 2.2f;
                move.Velocity = into * Math.Clamp(carry, 0f, move.RunSpeed * 0.6f);
                // Up out of a crouch: the crouch spring stands the body the rest of the way.
                move.Crouch = 1f; move.CrouchVelocity = 0f; move.CrouchHold = 0.05f;
                _ledgeCooldowns[entity] = cfg.Cooldown;
            }
        }

        if (move.Mode == MovementMode.Airborne) move.WallRunTime = 0f;
        transform.Position = pos;
        transform.Rotation = CombatMovementSystem.Orientation(up, move.Yaw);
        if (hasLoco)
        {
            ref var loco = ref entity.Get<ProceduralLocomotionComponent>();
            loco.MoveSpeed = 0f;
            loco.PendingTravel = 0f;
            loco.CycleLengthOverride = 0f;
            loco.Sneak = Math.Clamp(move.Crouch, 0f, 1f);
        }
    }

    private static float SmoothStep(float x) { x = Math.Clamp(x, 0f, 1f); return x * x * (3f - 2f * x); }

    /// <summary>
    /// Grip at an edge: a ledge (<see cref="TryLedge"/>) the way the keys push (else the facing; off a wall run, into the
    /// wall). On the ground the keys must push into the wall, so holding the button in front of a wall still blocks.
    /// </summary>
    public bool TryGripEdge(Entity entity, Vector3D<double> pos, Vector3 up, Vector3 forward, Vector3 wish, in CombatMovementComponent move,
                             out float top, out Vector3 normal, out float distance)
    {
        top = 0f; normal = Vector3.Zero; distance = 0f;
        Vector3 toward = move.Mode == MovementMode.WallRun ? -move.WallNormal : wish.LengthSquared() > 0.01f ? Vector3.Normalize(wish) : forward;
        if (!TryLedge(entity, pos, up, toward, in move, out top, out normal, out distance)) return false;
        if (Vector3.Dot(toward, -normal) < 0.5f) return false;
        if (move.Grounded && move.Mode != MovementMode.WallRun && Vector3.Dot(wish, -normal) < 0.5f) return false;
        return true;
    }
}
