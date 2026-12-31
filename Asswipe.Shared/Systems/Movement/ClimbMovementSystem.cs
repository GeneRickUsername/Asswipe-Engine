using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Skills;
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
    [Dependency] private SkillSystem _skills = default!;

    public const string ClimbSkillId = "Climbing";
    /// <summary>Minimum Climbing mastery required to scale sheer cliffs or smooth walls (matches SkillRules.LevelOf Master >= 88).</summary>
    public const int MasterClimbThreshold = 88;

    private readonly Dictionary<Entity, float> _climbCooldowns = new();
    private readonly Dictionary<Entity, Entity> _lastSurface = new();

    /// <summary>Counts free hands available for gripping a climb surface (2 = full grip, 1 = one-handed penalty, 0 = cannot climb).</summary>
    public static int FreeHands(Entity actor)
    {
        if (!SkeletonHierarchy.IsAlive(actor) || !actor.Has<HandsComponent>()) return 2;
        var hands = actor.Get<HandsComponent>().Hands;
        if (hands == null || hands.Length == 0) return 2;
        int free = 0;
        for (int i = 0; i < hands.Length; i++)
        {
            var h = hands[i];
            if (!SkeletonHierarchy.IsAlive(h) || !h.Has<HandComponent>()) continue;
            if (h.Get<HandComponent>().Held == Entity.Null) free++;
        }
        return free;
    }

    /// <summary>Resolves HackMaster-inspired Climbing check difficulty for a surface, enforcing Master-only sheer walls and free-hand penalties.</summary>
    public bool CheckClimbSkill(Entity actor, Entity surface, int maneuverPenalty = 0)
    {
        int freeHands = FreeHands(actor);
        if (freeHands <= 0) return false;

        TaskDifficulty baseDiff = TaskDifficulty.Average;
        bool masterOnly = false;
        if (SkeletonHierarchy.IsAlive(surface) && surface.Has<ClimbSurfaceComponent>())
        {
            var sc = surface.Get<ClimbSurfaceComponent>();
            baseDiff = sc.Difficulty;
            masterOnly = sc.MasterOnly;
        }

        if (masterOnly)
        {
            int mastery = actor.Has<SkillsComponent>() ? actor.Get<SkillsComponent>().MasteryOf(ClimbSkillId) : 0;
            if (mastery < MasterClimbThreshold) return false;
        }

        int handPenalty = freeHands == 1 ? 30 : 0;
        int totalDifficulty = (int)baseDiff + handPenalty + maneuverPenalty;
        return _skills.Check(actor, ClimbSkillId, totalDifficulty);
    }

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
    /// Grabbing a wall: the grab on button held facing a wall within arm's reach (the keys' way, else the facing).
    /// On the ground the keys must also push into it, so holding the button by a wall does nothing by itself; in the air (a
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
        var head = pos + (up * cfg.HeadHeight).ToDouble();
        return Core.WorldQuery.RaycastWorld(head, -n, _move.BodyRadius + cfg.HeadReach, out var top) && Vector3.Dot(top.Normal, n) > cfg.MinWallNormalDot;
    }

    public void StartClimb(Entity entity, ref CombatMovementComponent move, ref Vector3D<double> pos, Vector3 up, in WorldHit wall)
    {
        var cfg = Config(entity);
        // HackMaster Climbing skill check on climb start (terrain difficulty + free hands).
        if (!CheckClimbSkill(entity, wall.Surface))
        {
            _climbCooldowns[entity] = cfg.Cooldown;
            return;
        }
        _lastSurface[entity] = wall.Surface;
        Vector3 n = wall.Normal - up * Vector3.Dot(wall.Normal, up);
        if (n.LengthSquared() < 1e-6f) return;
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
        var chest = pos + (up * _move.ProbeHeight).ToDouble();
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
        else if (intent.Jump)
        {
            // Pushing up + Jump on a wall: dynamic Assassin's Creed upward leap/dyno to grab a higher hold (requires a skill check).
            if (intent.Move.Y > 0.35f && CheckClimbSkill(entity, _lastSurface.GetValueOrDefault(entity), maneuverPenalty: 15))
            {
                Leave(ref move, up * (move.WallJumpUpSpeed * 1.05f) - n * 0.4f);
            }
            else
            {
                Leave(ref move, n * (move.WallJumpOutSpeed * cfg.JumpOutShare) + up * (move.WallJumpUpSpeed * cfg.JumpUpShare));
                move.Yaw = CombatMovementSystem.YawOf(up, n);
            }
        }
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
            // Force-driven CoM climb: climbing upward fights gravity with distinct reach -> plant -> pull surges,
            // climbing downward accelerates gently with gravity, and lateral traverse shifts CoM weight via move.Tilt.
            float travelSum = move.ClimbTravel.X + move.ClimbTravel.Y;
            float strokePhase = MathF.Sin(travelSum * (MathF.PI / 0.42f));
            float pullFactor = want.Y > 0.05f ? (0.45f + 0.85f * strokePhase * strokePhase) : (want.Y < -0.05f ? 1.18f : 1.0f);
            float effectiveAccel = (want.Y > 0.05f ? cfg.Accel * 0.72f : cfg.Accel * 1.15f) * dt;
            Vector2 targetVel = new Vector2(want.X, want.Y * pullFactor);
            move.ClimbVelocity = new Vector2(
                move.ClimbVelocity.X + Math.Clamp(targetVel.X - move.ClimbVelocity.X, -effectiveAccel, effectiveAccel),
                move.ClimbVelocity.Y + Math.Clamp(targetVel.Y - move.ClimbVelocity.Y, -effectiveAccel, effectiveAccel));
            Vector3 vel = right * move.ClimbVelocity.X + up * move.ClimbVelocity.Y;
            pos += (vel * dt).ToDouble();
            move.ClimbTravel += new Vector2(MathF.Abs(vel.X), MathF.Abs(vel.Y)) * dt;
            move.Velocity = vel;
            // Weight shift / CoM lean toward the active reach direction.
            Vector2 wantLean = new Vector2(Math.Clamp(move.ClimbVelocity.X * 0.12f, -0.25f, 0.25f), Math.Clamp(move.ClimbVelocity.Y * 0.08f, -0.2f, 0.2f));
            move.Tilt = Vector2.Lerp(move.Tilt, wantLean, MathF.Min(1f, 8f * dt));

            var chest = pos + (up * _move.ProbeHeight).ToDouble();
            var head = pos + (up * cfg.HeadHeight).ToDouble();
            bool wallAtHead = Core.WorldQuery.RaycastWorld(head, into, move.ClimbDistance + cfg.FaceReach, out var headHit) && Vector3.Dot(headHit.Normal, n) > cfg.MinWallNormalDot;
            if (!wallAtHead && move.ClimbVelocity.Y > 0f)
            {
                // Surface transition over the top (ledge / beam): roll a Climbing transition check.
                if (_ledges.TryLedge(entity, pos, up, into, in move, out float top, out Vector3 ledgeNormal, out float ledgeDist))
                {
                    if (CheckClimbSkill(entity, _lastSurface.GetValueOrDefault(entity), maneuverPenalty: 10))
                    {
                        _ledges.GrabLedge(entity, ref move, ref pos, up, top, ledgeNormal, ledgeDist, true);
                        if (move.Mode == MovementMode.LedgeHang) { move.Mode = MovementMode.LedgeClimb; move.LedgeTime = 0f; }
                        _climbCooldowns[entity] = cfg.Cooldown;
                    }
                    else Leave(ref move, n * cfg.LeaveSpeed);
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
                    // Transitioning onto a new surface rolls a Climbing transition check.
                    if (_lastSurface.TryGetValue(entity, out var prevSurf) && prevSurf != face.Surface && face.Surface != Entity.Null)
                    {
                        if (!CheckClimbSkill(entity, face.Surface, maneuverPenalty: 10))
                        {
                            Leave(ref move, n * cfg.LeaveSpeed);
                        }
                        else _lastSurface[entity] = face.Surface;
                    }
                    if (move.Mode == MovementMode.Climb)
                    {
                        // Follow the face round bends, held at the climbing distance.
                        Vector3 fn = face.Normal - up * Vector3.Dot(face.Normal, up);
                        if (fn.LengthSquared() > 1e-4f) move.WallNormal = Vector3.Normalize(fn);
                        pos += (into * (face.Distance - move.ClimbDistance) * MathF.Min(1f, cfg.FollowRate * dt)).ToDouble();
                    }
                }
                else Leave(ref move, Vector3.Zero); // nothing to hold

                // Down onto the floor: stand.
                if (move.Mode == MovementMode.Climb && move.ClimbVelocity.Y < 0f
                    && Core.WorldQuery.RaycastWorld(pos + (up * cfg.FloorProbeHeight).ToDouble(), -up, cfg.FloorProbeLength, out var floor) && Vector3.Dot(floor.Normal, up) > cfg.MinWallNormalDot)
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
