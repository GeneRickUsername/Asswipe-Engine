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
        var low = (pos + (up * MathF.Max(cfg.FaceProbeMinHeight, move.LedgeMinHeight - cfg.FaceProbeDrop)).ToDouble()).ToFloat();
        if (!Core.WorldQuery.RaycastWorld(low, toward, reach, out var face) || MathF.Abs(Vector3.Dot(face.Normal, up)) > cfg.MaxFaceNormalUp) return false;
        Vector3 n = face.Normal - up * Vector3.Dot(face.Normal, up);
        if (n.LengthSquared() < 1e-6f) return false;
        n = Vector3.Normalize(n);
        Vector3 into = -n;
        float inDist = face.Distance * MathF.Max(0.2f, Vector3.Dot(toward, into));

        // Down onto the top just past the face.
        float above = move.LedgeMaxHeight + cfg.TopProbeMargin;
        var origin = (pos + (up * above + into * (inDist + cfg.TopProbeForward)).ToDouble()).ToFloat();
        float span = above - move.LedgeMinHeight + cfg.TopSpanMargin;
        if (!Core.WorldQuery.RaycastWorld(origin, -up, span, out var surface) || Vector3.Dot(surface.Normal, up) < cfg.MinTopNormalUp) return false;
        float h = above - surface.Distance;
        if (h < move.LedgeMinHeight || h > move.LedgeMaxHeight) return false;

        // The face goes all the way up to the lip (a ray in just under it hits the same wall), and nothing is just above it.
        var lipOrigin = (pos + (up * (h - cfg.LipInset)).ToDouble()).ToFloat();
        if (!Core.WorldQuery.RaycastWorld(lipOrigin, into, inDist + cfg.LipRayExtra, out var lip) || Vector3.Dot(lip.Normal, n) < cfg.MinLipNormalDot) return false;
        var overOrigin = (pos + (up * (h + cfg.HeadroomHeight)).ToDouble()).ToFloat();
        if (Core.WorldQuery.RaycastWorld(overOrigin, into, lip.Distance + cfg.LipRayExtra, out _)) return false;
        // Room to stand on top.
        var standOrigin = (pos + (up * (h + cfg.StandLift) + into * (lip.Distance + cfg.StandForward)).ToDouble()).ToFloat();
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
        move.WallNormal = normal;
        move.WallIsFront = true;
        move.Yaw = CombatMovementSystem.YawOf(up, into);
        move.Velocity = Vector3.Zero;
        move.Grounded = false;
        move.Maneuver = Maneuver.None;
        move.Tilt = Vector2.Zero; move.TiltVelocity = Vector2.Zero;
        move.Crouch = 0f; move.CrouchVelocity = 0f; move.LandingPending = 0f;
        move.LedgeTime = 0f; move.ShimmyVelocity = 0f; move.ClimbRise = 0f; move.ClimbForward = 0f;
        var cfg = Config(entity);
        float hangDist = _move.BodyRadius + cfg.HangStandoff;
        if (top < move.HangHeight - cfg.MantleMargin && climbing)
        {
            // A mantle: no hang, straight into the pull-up from here (only while the keys push up: otherwise it hangs).
            move.Mode = MovementMode.LedgeClimb;
            move.LedgeHeight = top;
            move.LedgeDistance = distance;
            return;
        }
        pos += (up * (top - move.HangHeight) + into * (distance - hangDist)).ToDouble();
        move.Mode = MovementMode.LedgeHang;
        move.LedgeHeight = move.HangHeight;
        move.LedgeDistance = hangDist;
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
        move.Tilt = Vector2.Zero; move.TiltVelocity = Vector2.Zero;
        move.LedgeTime += dt;

        if (move.Mode == MovementMode.LedgeHang)
        {
            float push = Vector3.Dot(wish, into), away = Vector3.Dot(wish, n);
            if (intent.Duck || (away > 0.7f && move.LedgeTime > cfg.LetGoMinTime))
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

                // Stay on the edge (it may slope or bend); let go if it is gone.
                if (TryLedge(entity, pos, up, into, in move, out float top, out Vector3 normal, out float distance))
                {
                    pos += (up * (top - move.HangHeight) + into * (distance - move.LedgeDistance)).ToDouble();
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
                move.Velocity = Vector3.Zero;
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
