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
/// Climbing a wall: grabbing it (<see cref="TryStartClimb"/>, <see cref="StartClimb"/>) and moving on it (<see cref="StepClimb"/>).
/// CombatMovementSystem decides when to reach for a wall and hands the body to this while it climbs. The free climb is switched
/// off in CombatMovementSystem (grip catches edges only, see LedgeMovementSystem); this is kept for later. The probes and the
/// feel are in <see cref="ClimbMoveConfigComponent"/>; the speeds are on <see cref="CombatMovementComponent"/>.
/// </summary>
public sealed class ClimbMovementSystem : EntitySystem
{
    [Dependency] private CombatMovementSystem _move = default!;
    [Dependency] private LedgeMovementSystem _ledges = default!;

    private readonly Dictionary<Entity, float> _climbCooldowns = new();

    public static ClimbMoveConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<ClimbMoveConfigComponent>() ? e.Get<ClimbMoveConfigComponent>() : new ClimbMoveConfigComponent();

    /// <summary>Whether the hands can't catch a wall yet (just let go of one).</summary>
    public bool OnCooldown(Entity e) => _climbCooldowns.ContainsKey(e);

    /// <summary>Counts the climb cooldown down.</summary>
    public void TickCooldown(Entity e, float dt)
    {
        if (_climbCooldowns.TryGetValue(e, out float cc)) { if (cc - dt <= 0f) _climbCooldowns.Remove(e); else _climbCooldowns[e] = cc - dt; }
    }

    /// <summary>
    /// Grabbing a wall: the block / climb button held facing a wall within arm's reach (the keys' way, else the facing).
    /// On the ground the keys must also push into it, so holding the button against a wall still blocks; in the air (a
    /// jump, a fall, a wall run) the hands catch it straight away.
    /// </summary>
    public bool TryStartClimb(Entity entity, Vector3D<double> pos, Vector3 up, Vector3 forward, Vector3 wish, in CombatMovementComponent move, out WorldHit wall)
    {
        wall = default;
        var cfg = Config(entity);
        Vector3 toward = move.Mode == MovementMode.WallRun ? -move.WallNormal : wish.LengthSquared() > 0.01f ? Vector3.Normalize(wish) : forward;
        var chest = pos + (up * _move.ProbeHeight).ToDouble();
        if (!_move.TryWall(chest, toward, up, out wall, _move.BodyRadius + cfg.GrabReach)) return false;
        Vector3 n = wall.Normal;
        if (Vector3.Dot(toward, -n) < cfg.MinGripDot) return false;
        if (move.Grounded && move.Mode != MovementMode.WallRun && Vector3.Dot(wish, -n) < cfg.MinGripDot) return false;
        // Something to hold at head height too (not a knee-high block: that is a step or a mantle).
        var head = (pos + (up * cfg.HeadHeight).ToDouble()).ToFloat();
        return Core.WorldQuery.RaycastWorld(head, -n, _move.BodyRadius + cfg.HeadReach, out var top) && Vector3.Dot(top.Normal, n) > cfg.MinWallNormalDot;
    }

    public void StartClimb(Entity entity, ref CombatMovementComponent move, ref Vector3D<double> pos, Vector3 up, in WorldHit wall)
    {
        var cfg = Config(entity);
        Vector3 n = wall.Normal - up * Vector3.Dot(wall.Normal, up);
        n = Vector3.Normalize(n);
        move.Mode = MovementMode.Climb;
        move.WallNormal = n;
        move.WallIsFront = true;
        move.Yaw = CombatMovementSystem.YawOf(up, -n);
        move.Grounded = false;
        move.Maneuver = Maneuver.None;
        move.Velocity = Vector3.Zero;
        move.ClimbVelocity = Vector2.Zero;
        move.Tilt = Vector2.Zero; move.TiltVelocity = Vector2.Zero;
        move.Crouch = 0f; move.CrouchVelocity = 0f; move.LandingPending = 0f;
        move.WallRunTime = 0f;
        // Square to the face at the climbing distance (a step up off the floor, so the feet find the wall).
        var chest = (pos + (up * _move.ProbeHeight).ToDouble()).ToFloat();
        float dist = Core.WorldQuery.RaycastWorld(chest, -n, 2f, out var square) ? square.Distance : move.ClimbDistance;
        pos += (-n * (dist - move.ClimbDistance) + up * cfg.GrabLift).ToDouble();
    }

    /// <summary>
    /// On the wall: W/S climb up and down, A/D along it, at <see cref="CombatMovementComponent.ClimbSpeed"/> (easing in
    /// and out). The body faces the face and is held off it; it follows the face round bends. Moving along stops where
    /// the wall ends; climbing up past its top pulls up over the edge (or hangs from it); climbing down onto the floor
    /// stands. Letting go of the button drops; Space kicks off the wall.
    /// </summary>
    public void StepClimb(Entity entity, ref CombatMovementComponent move, ref TransformComponent transform, Vector3D<double> pos, Vector3 up, in MovementIntent intent, float dt)
    {
        var cfg = Config(entity);
        Vector3 n = move.WallNormal, into = -n;
        Vector3 right = Vector3.Normalize(Vector3.Cross(into, up));
        move.Yaw = CombatMovementSystem.YawOf(up, into);
        move.Grounded = false;
        move.Tilt = Vector2.Zero; move.TiltVelocity = Vector2.Zero;
        bool hasLoco = entity.Has<ProceduralLocomotionComponent>();

        void Leave(ref CombatMovementComponent m, Vector3 velocity)
        {
            m.Mode = MovementMode.Airborne;
            m.Velocity = velocity;
            m.ClimbVelocity = Vector2.Zero;
            _climbCooldowns[entity] = cfg.Cooldown;
        }

        if (!intent.Grip) Leave(ref move, n * cfg.LeaveSpeed);
        else if (intent.Jump) { Leave(ref move, n * (move.WallJumpOutSpeed * cfg.JumpOutShare) + up * (move.WallJumpUpSpeed * cfg.JumpUpShare)); move.Yaw = CombatMovementSystem.YawOf(up, n); }
        else
        {
            Vector2 want = new Vector2(intent.Move.X, intent.Move.Y);
            if (want.LengthSquared() > 1f) want = Vector2.Normalize(want);
            want *= move.ClimbSpeed;
            // Along the wall only while it goes on that way.
            if (MathF.Abs(want.X) > 1e-3f)
            {
                var side = pos + (up * _move.ProbeHeight + right * (MathF.Sign(want.X) * cfg.SideOffset)).ToDouble();
                if (!_move.TryWall(side, into, up, out var sideHit, move.ClimbDistance + cfg.SideReach) || Vector3.Dot(sideHit.Normal, n) < cfg.MinWallNormalDot) want.X = 0f;
            }
            float accel = cfg.Accel * dt;
            move.ClimbVelocity = new Vector2(
                move.ClimbVelocity.X + Math.Clamp(want.X - move.ClimbVelocity.X, -accel, accel),
                move.ClimbVelocity.Y + Math.Clamp(want.Y - move.ClimbVelocity.Y, -accel, accel));
            Vector3 vel = right * move.ClimbVelocity.X + up * move.ClimbVelocity.Y;
            pos += (vel * dt).ToDouble();
            move.ClimbTravel += new Vector2(MathF.Abs(move.ClimbVelocity.X), MathF.Abs(move.ClimbVelocity.Y)) * dt;
            move.Velocity = vel;

            var chest = pos + (up * _move.ProbeHeight).ToDouble();
            var head = (pos + (up * cfg.HeadHeight).ToDouble()).ToFloat();
            bool wallAtHead = Core.WorldQuery.RaycastWorld(head, into, move.ClimbDistance + cfg.FaceReach, out var headHit) && Vector3.Dot(headHit.Normal, n) > cfg.MinWallNormalDot;
            if (!wallAtHead && move.ClimbVelocity.Y > 0f)
            {
                // The top: over the edge (a hang first when it is still high), else stop at it.
                if (_ledges.TryLedge(entity, pos, up, into, in move, out float top, out Vector3 ledgeNormal, out float ledgeDist))
                {
                    _ledges.GrabLedge(entity, ref move, ref pos, up, top, ledgeNormal, ledgeDist, true);
                    if (move.Mode == MovementMode.LedgeHang) { move.Mode = MovementMode.LedgeClimb; move.LedgeTime = 0f; } // still climbing: straight over
                    _climbCooldowns[entity] = cfg.Cooldown;
                }
                else
                {
                    pos -= (up * (move.ClimbVelocity.Y * dt)).ToDouble();
                    move.ClimbVelocity = move.ClimbVelocity with { Y = 0f };
                }
            }
            if (move.Mode == MovementMode.Climb)
            {
                if (_move.TryWall(chest, into, up, out var face, move.ClimbDistance + cfg.FaceReach) && Vector3.Dot(face.Normal, n) > cfg.MinGripDot)
                {
                    // Follow the face round bends, held at the climbing distance.
                    Vector3 fn = face.Normal - up * Vector3.Dot(face.Normal, up);
                    if (fn.LengthSquared() > 1e-4f) move.WallNormal = Vector3.Normalize(fn);
                    pos += (into * (face.Distance - move.ClimbDistance) * MathF.Min(1f, cfg.FollowRate * dt)).ToDouble();
                }
                else Leave(ref move, Vector3.Zero); // nothing to hold

                // Down onto the floor: stand.
                if (move.Mode == MovementMode.Climb && move.ClimbVelocity.Y < 0f
                    && Core.WorldQuery.RaycastWorld((pos + (up * cfg.FloorProbeHeight).ToDouble()).ToFloat(), -up, cfg.FloorProbeLength, out var floor) && Vector3.Dot(floor.Normal, up) > cfg.MinWallNormalDot)
                {
                    pos += (up * (cfg.FloorProbeHeight - floor.Distance)).ToDouble();
                    move.Mode = move.InFreeZone ? MovementMode.Free : MovementMode.Lane;
                    move.Grounded = true;
                    move.Velocity = Vector3.Zero;
                    move.ClimbVelocity = Vector2.Zero;
                    _climbCooldowns[entity] = cfg.Cooldown;
                }
            }
        }

        transform.Position = pos;
        transform.Rotation = CombatMovementSystem.Orientation(up, move.Yaw);
        if (hasLoco)
        {
            ref var loco = ref entity.Get<ProceduralLocomotionComponent>();
            loco.MoveSpeed = 0f;
            loco.PendingTravel = 0f;
            loco.CycleLengthOverride = 0f;
            loco.Sneak = 0f;
        }
    }
}
