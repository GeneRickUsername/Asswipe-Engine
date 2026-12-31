using System.Numerics;
using Asswipe.Shared.Events.Space;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Furniture;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Physics;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Client.Systems.Movement;

/// <summary>
/// Long falls. A character that has been falling fast for too long (off the edge of the arena, down a pit) turns into a
/// flailing active ragdoll that keeps its momentum, driven by a three-pose animation the ragdoll's muscles track:
/// <list type="bullet">
/// <item><see cref="FlailPoses"/>: three flail poses the body cycles through (A, B, C, A, ...) every
/// <see cref="FlailCycleTime"/>, with a light procedural swing on top, while nothing is near;</item>
/// <item><see cref="ProtectPose"/>: arms wrapped over the head, knees up, when any surface comes within
/// <see cref="ProtectRange"/>;</item>
/// <item><see cref="BracePose"/>: arms straight out in front to take the hit, when a surface is close in front of the chest
/// (within <see cref="BraceRange"/>).</item>
/// </list>
/// The character root follows the pelvis down (so the camera, kill height and get-up go with the body). Landing is the
/// ragdoll's: impact damage (RagdollSystem) and HitReactionSystem's get-up once it lies still.
/// Runs at Main / -51: after movement (-70), NerveSystem (-53) and before animation evaluation (-50).
/// </summary>
public sealed class FallSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private HitReactionSystem _reactions = default!;
    [Dependency] private GetUpSystem _getUp = default!;
    [Dependency] private Asswipe.Shared.Systems.TransformRecursionSystem _transforms = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -51;

    /// <summary>The flail keys, cycled in order and back to the first (each a full pose: arms and legs somewhere new).</summary>
    public static readonly string[] FlailPoses = { "Fall_Flail_A", "Fall_Flail_B", "Fall_Flail_C" };
    /// <summary>Seconds to travel from one flail key to the next.</summary>
    public float FlailCycleTime { get; set; } = 0.32f;
    /// <summary>Share of the old procedural windmill kept on top of the flail keys (0 = the keys alone).</summary>
    public float FlailSwing { get; set; } = 0.35f;
    public const string ProtectPose = "Fall_ProtectHead";
    public const string BracePose = "Fall_Brace";

    /// <summary>Falling faster than this (m/s)...</summary>
    public float FlailSpeed { get; set; } = 13.5f;
    /// <summary>...for this long (s), or falling at all for <see cref="FlailFallTime"/>, starts the flail.</summary>
    public float FlailDelay { get; set; } = 0.65f;
    /// <summary>A knocked-down body moving faster than this (m/s) is driven by the flail / protect / brace poses too.</summary>
    public float KnockdownFlailSpeed { get; set; } = 3f;
    public float FlailFallTime { get; set; } = 2.4f;
    /// <summary>Muscle of the flailing ragdoll (enough to show the poses, not to hold the body rigid).</summary>
    public float FlailMuscle { get; set; } = 0.6f;
    /// <summary>Any surface this close (m) makes the arms protect the head.</summary>
    public float ProtectRange { get; set; } = 3.5f;
    /// <summary>A surface this close (m) in front of the chest makes the arms brace.</summary>
    public float BraceRange { get; set; } = 2.5f;
    /// <summary>Down on the floor (below <see cref="GroundedSpeed"/> m/s for a moment), the reactions change: a surface within
    /// <see cref="HeadGuardRange"/> of the head brings the arms up round it, one within <see cref="FaceGuardRange"/> in front of
    /// the face covers the face, and pain (<see cref="WritheFromPain"/> of the ragdoll pain and up) makes it writhe.</summary>
    public float GroundedSpeed { get; set; } = 1.5f;
    public float HeadGuardRange { get; set; } = 0.55f;
    public float FaceGuardRange { get; set; } = 0.5f;
    /// <summary>Share of the nerves' ragdoll pain where the writhing starts (it is full at the ragdoll pain).</summary>
    public float WritheFromPain { get; set; } = 0.2f;
    /// <summary>Writhing in pain: how fast the legs run through the flail keys (times the flight's cycle), how much of
    /// them they take, the kicks' speed (rad/s of their beat) and the muscle it all gets at full pain.</summary>
    public float WritheKickRate { get; set; } = 1.4f;
    public float WritheLegWeight { get; set; } = 0.85f;
    public float WritheKickSpeed { get; set; } = 13f;
    public float WritheMuscle { get; set; } = 0.7f;
    /// <summary>Muscle the clutching arms get while down (at full clutch), so the hands stay on the wound.</summary>
    public float ClutchMuscle { get; set; } = 0.6f;
    /// <summary>Pose that covers the face/head against impending impact.</summary>
    public string FaceGuardPose { get; set; } = "Fall_ProtectHead";
    /// <summary>Muscle the down reactions get (at full weight) so the poses show on a weak, knocked-down body.</summary>
    public float DownReactionMuscle { get; set; } = 0.45f;
    /// <summary>Seconds the guards stay up after a hit or a tumble (the alarm fades over this).</summary>
    public float AlarmTime { get; set; } = 1.5f;

    /// <summary>Pelvis height above the root when following the body (m).</summary>
    public float RootBelowPelvis { get; set; } = 0.95f;

    public sealed class FallState
    {
        public bool Flailing;
        public float FastTime;
        public float Time;
        public float Protect;
        public float Brace;
        public float AirFaceGuard;
        public float NearestSurface = float.PositiveInfinity;
        public float FrontSurface = float.PositiveInfinity;
        public float AirFaceSurface = float.PositiveInfinity;
        public Vector3D<double> PlacedRoot;
        /// <summary>Started by a real fall or flight (it holds the body down while it moves fast).</summary>
        public bool Flew;
        /// <summary>Slowed down on the floor: the down reactions (writhe, guard the head, cover the face) instead of the flight's.</summary>
        public bool Grounded;
        public float SlowTime;
        public float Writhe, HeadGuard, FaceGuard;
        /// <summary>How much the hands are on a wound (NerveSystem's clutch): the writhing leaves the arms to it.</summary>
        public float Clutch;
        /// <summary>1 right after a hit or while tumbling, fading: the guards only come up while something is happening.</summary>
        public float Alarm;
        public float HeadSurface = float.PositiveInfinity, FaceSurface = float.PositiveInfinity;
    }

    private readonly Dictionary<Entity, FallState> _states = new();
    private readonly List<Entity> _scratch = new();
    private readonly QueryDescription _query = new QueryDescription().WithAll<CombatMovementComponent, RagdollComponent, TransformComponent>();
    private Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);  // the shared per-rig map (SkeletonHierarchy.BoneMap): read only

    /// <summary>Speed along the surface normal of the last crash taken as an impact (tests; 0 = too soft to hurt).</summary>
    public float LastCrashImpactSpeed;

    /// <summary>Fall state of a character (tests, debug).</summary>
    public FallState? StateOf(Entity rig) => _states.TryGetValue(rig, out var s) ? s : null;

    private static readonly Vector3[] ProbeDirections =
    {
        -Vector3.UnitY, Vector3.UnitY, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ,
        Vector3.Normalize(new Vector3(1, -1, 0)), Vector3.Normalize(new Vector3(-1, -1, 0)),
        Vector3.Normalize(new Vector3(0, -1, 1)), Vector3.Normalize(new Vector3(0, -1, -1))
    };

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        _scratch.Clear();
        Core.World.Query(in _query, (Entity e) => _scratch.Add(e));
        bool crowd = _scratch.Count > 40;
        uint frame = Timing.CurFrame;
        foreach (var rig in _scratch)
        {
            if (!_states.TryGetValue(rig, out var state)) _states[rig] = state = new FallState();
            if (Chairs.Buckled(rig))
            {
                // Buckled into a chair it can't fall.
                if (state.Flailing) End(state);
                rig.Get<CombatMovementComponent>().Crashed = false;
                state.FastTime = 0f;
                continue;
            }
            if (crowd && !rig.Get<CombatMovementComponent>().PlayerControlled)
            {
                bool activeAir = state.Flailing && !state.Grounded;
                if (!activeAir)
                {
                    if ((((uint)rig.Id + frame) & 3u) != 0u) continue;
                    float stepDt = MathF.Min(0.1f, deltaTime * 4f);
                    if (state.Flailing) StepFlail(rig, state, stepDt);
                    else WatchFall(rig, state, stepDt);
                    continue;
                }
            }
            if (state.Flailing) StepFlail(rig, state, deltaTime);
            else WatchFall(rig, state, deltaTime);
        }
        if (_states.Count > _scratch.Count + 8)
            foreach (var dead in _states.Keys.Where(k => !SkeletonHierarchy.IsAlive(k)).ToList()) _states.Remove(dead);
    }

    private void WatchFall(Entity rig, FallState state, float dt)
    {
        var move = rig.Get<CombatMovementComponent>();
        var ragdoll = rig.Get<RagdollComponent>();
        bool dead = rig.Has<DeadComponent>();
        if (move.Crashed)
        {
            // Slammed into something (a high-speed hit, or anything mid air roll): transfer any air-roll spin
            // angular velocity into the ragdoll so it tumbles seamlessly out of the flip.
            Vector3 spin = AirRollAngularVelocity(rig, in move);
            rig.Get<CombatMovementComponent>().Crashed = false;
            if (!dead && ragdoll.Mode == RagdollMode.Animated && StartFlail(rig, move.CrashVelocity, spin))
            {
                // The hit itself, as a ragdoll body hitting that surface: damage and a mark from the speed along its normal.
                LastCrashImpactSpeed = _ragdolls.SurfaceImpact(rig, move.CrashImpactVelocity, move.CrashNormal);
                return;
            }
        }
        float gScale = BodyCenterOfMass.GravityVelocityScale(BodyCenterOfMass.GravityOf(rig));
        float down = -Vector3.Dot(move.Velocity, CombatMovementSystem.UpOf(rig));
        state.FastTime = !move.Grounded && down > FlailSpeed * gScale ? state.FastTime + dt : 0f;
        // Any knockdown that sends the body flying (a launch, a big hit, a fall off a ledge mid-ragdoll) is driven by the
        // same three poses while it moves fast (Overgrowth's active ragdoll: flail in the open, curl up near a surface,
        // brace against one in front). A ragdoll gone limp on purpose (the ragdoll key) has no muscle to show them, but the
        // character follows its body all the same.
        if (!dead && (ragdoll.Mode is RagdollMode.Active or RagdollMode.Limp) && rig.Has<HitReactionComponent>())
        {
            ref var r = ref rig.Get<HitReactionComponent>();
            if (r.KnockedDown)
            {
                // Flying (a launch, a big hit): use whole-body CoM speed scaled to local gravity.
                bool flying = _ragdolls.CenterOfMassSpeed(rig) > KnockdownFlailSpeed * gScale;
                state.Flailing = true;
                state.Flew = false;
                state.Grounded = !flying;
                state.SlowTime = 0f;
                state.Time = 0f;
                state.Protect = state.Brace = state.AirFaceGuard = 0f;
                state.Writhe = state.HeadGuard = state.FaceGuard = 0f;
                state.Alarm = 1f;
                state.PlacedRoot = rig.Get<TransformComponent>().Position;
                r.RecoveryPhase = flying ? FallRecoveryPhase.AirborneFall : FallRecoveryPhase.GroundedDown;
            }
            return;
        }
        if (move.Grounded || dead || ragdoll.Mode != RagdollMode.Animated) return;
        float dynamicFallTime = FlailFallTime / MathF.Max(0.35f, gScale);
        if (state.FastTime < FlailDelay && move.FallTime < dynamicFallTime) return;

        // Go: the ragdoll takes over with the character's momentum.
        StartFlail(rig, move.Velocity);
    }

    /// <summary>Computes the world-space angular velocity (rad/s) of an active air roll for seamless ragdoll handoff.</summary>
    private static Vector3 AirRollAngularVelocity(Entity rig, in CombatMovementComponent move)
    {
        if (move.Maneuver != Maneuver.AirFlip || !rig.Has<TransformComponent>()) return Vector3.Zero;
        float flipTime = MathF.Max(0.15f, move.FlipTime);
        float u = Math.Clamp(move.RollPhase, 0f, 1f);
        const float h = 1e-3f;
        float rate = (Asswipe.Shared.Movement.MovementManeuvers.FlipCurve(MathF.Min(1f, u + h), move.FlipAnticipation)
                    - Asswipe.Shared.Movement.MovementManeuvers.FlipCurve(MathF.Max(0f, u - h), move.FlipAnticipation)) / (2f * h);
        float radPerSec = Math.Clamp(rate * (2f * MathF.PI) / flipTime, -20f, 20f);
        var dLocal = new Vector3(MathF.Sin(move.RollHeading), 0f, MathF.Cos(move.RollHeading));
        Vector3 axisLocal = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, dLocal));
        Vector3 axisWorld = Vector3.Transform(axisLocal, rig.Get<TransformComponent>().Rotation);
        return axisWorld * radPerSec;
    }

    /// <summary>
    /// Throws the character into the flailing fall now, moving at <paramref name="velocity"/> (long falls start it by
    /// themselves; launches and explosions can call it). Returns false when it cannot ragdoll.
    /// </summary>
    public bool StartFlail(Entity rig, Vector3 velocity, Vector3 angularVelocity = default)
    {
        if (!_states.TryGetValue(rig, out var state)) _states[rig] = state = new FallState();
        if (!_reactions.KnockDown(rig, FlailMuscle)) return false;
        _ragdolls.QueueVelocity(rig, velocity, angularVelocity);
        state.Flailing = true;
        state.Flew = true;
        state.Grounded = false;
        state.SlowTime = 0f;
        state.Time = 0f;
        state.Protect = state.Brace = state.AirFaceGuard = 0f;
        state.Writhe = state.HeadGuard = state.FaceGuard = 0f;
        state.Alarm = 1f;
        state.PlacedRoot = rig.Get<TransformComponent>().Position;
        if (rig.Has<HitReactionComponent>())
        {
            ref var r = ref rig.Get<HitReactionComponent>();
            r.AirborneHold = true;
            r.RecoveryPhase = FallRecoveryPhase.AirborneFall;
        }
        return true;
    }

    /// <summary>Going through a wormhole doesn't end a fall.</summary>
    [Event]
    public void OnCrossed(Entity<RagdollComponent> rig, ref SpaceCrossedEvent ev)
    {
        if (_states.TryGetValue(rig.Owner, out var state)) state.PlacedRoot = ev.To;
    }

    private void StepFlail(Entity rig, FallState state, float dt)
    {
        var mode = rig.Get<RagdollComponent>().Mode;
        bool knockedDown = rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().KnockedDown;
        ref var transform = ref rig.Get<TransformComponent>();

        // Respawned (kill height) or got up: the fall is over.
        bool teleported = Vector3D.Distance(transform.Position, state.PlacedRoot) > 5.0;
        if (teleported && mode is RagdollMode.Active)
        {
            _ragdolls.ExitRagdoll(rig, 0f);
            if (rig.Has<HitReactionComponent>())
            {
                ref var r = ref rig.Get<HitReactionComponent>();
                r.KnockedDown = false; r.HeldDown = false; r.AirborneHold = false; r.StillTime = 0f;
                r.RecoveryPhase = FallRecoveryPhase.Standing;
                if (rig.Has<RagdollComponent>())
                {
                    ref var rd = ref rig.Get<RagdollComponent>();
                    rd.Muscle = r.RestoreMuscle; rd.Balance = r.RestoreBalance; rd.PoseMatch = r.RestorePoseMatch;
                }
            }
            End(state);
            return;
        }
        if (!knockedDown || mode is not (RagdollMode.Active or RagdollMode.Limp))
        {
            if (rig.Has<HitReactionComponent>()) rig.Get<HitReactionComponent>().AirborneHold = false;
            End(state);
            return;
        }

        if (rig.Get<RagdollComponent>().AtRest)
        {
            if (rig.Has<HitReactionComponent>()) rig.Get<HitReactionComponent>().AirborneHold = false;
            return;
        }
        state.Time += dt;
        if (!_ragdolls.TryGetRootBodyPose(rig, out var pelvis, out _)) return;
        float gScale = BodyCenterOfMass.GravityVelocityScale(BodyCenterOfMass.GravityOf(rig));
        float speed = _ragdolls.CenterOfMassSpeed(rig);

        // Follow the body down with the root using the unified floor-projection helper shared with GetUpSystem.
        var p = pelvis;
        Vector3 up = CombatMovementSystem.UpOf(rig);
        Quaternion tilt = Upright.Tilt(up);
        _getUp.MeasureGroundBelow(rig, p, up, out float below);
        var newPos = pelvis - (up * below).ToDouble();
        bool moved = (newPos - transform.Position).LengthSquared > 1e-4;
        transform.Position = newPos;
        state.PlacedRoot = newPos;
        if (moved) _transforms.MarkDirty(rig);

        if (mode == RagdollMode.Limp) return;

        // Flying or down: down once whole-body CoM speed settles, flying again if launched.
        float flailThreshold = KnockdownFlailSpeed * gScale;
        float groundThreshold = GroundedSpeed * gScale;
        if (speed > flailThreshold) { state.Grounded = false; state.SlowTime = 0f; }
        else if (speed < groundThreshold) { state.SlowTime += dt; if (state.SlowTime > 0.25f) state.Grounded = true; }
        state.Alarm = MathF.Max(speed > groundThreshold ? 1f : 0f, state.Alarm - dt / MathF.Max(0.1f, AlarmTime));
        if (state.Grounded)
        {
            StepDown(rig, state, dt);
            HoldDownWhileFlying(rig, state, speed, gScale);
            return;
        }

        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        bool distant = eye != default && (p - eye).LengthSquared > 18.0 * 18.0
            && !(rig.Has<CombatMovementComponent>() && rig.Get<CombatMovementComponent>().PlayerControlled);
        if (distant)
        {
            state.NearestSurface = below;
            state.FrontSurface = float.PositiveInfinity;
            state.AirFaceSurface = float.PositiveInfinity;
            HoldDownWhileFlying(rig, state, speed, gScale);
            return;
        }

        // What is near: evaluate head/face proximity, falling velocity, and pitch angle so airborne characters
        // shield their face when falling face-first toward terrain, or wrap arms over their head otherwise.
        _bones = SkeletonHierarchy.BoneMap(rig);
        Vector3D<double> chest = p;
        Vector3 chestForward = Vector3.UnitZ;
        if (_bones.TryGetValue("chest", out var chestBone))
        {
            var m = SkeletonHierarchy.ComputeWorldMatrix(chestBone);
            chest = m.GetTranslation();
            chestForward = Vector3.Transform(Vector3.UnitZ, BoneColliderMath.ExtractRotation(m)); // +Z is forward on this rig
        }
        Vector3D<double> headPos = chest;
        Vector3 faceForward = chestForward;
        if (_bones.TryGetValue("head", out var headBone))
        {
            var hm = SkeletonHierarchy.ComputeWorldMatrix(headBone);
            headPos = hm.GetTranslation();
            faceForward = Vector3.Transform(Vector3.UnitZ, BoneColliderMath.ExtractRotation(hm));
        }

        // Speed-scaled look-ahead distance along the actual fall/impact trajectory (time-to-impact awareness).
        float speedFactor = Math.Clamp(speed / 6.0f, 0.4f, 1.8f);
        float dynamicProtectRange = Math.Clamp(ProtectRange * speedFactor, 2.2f, 6.0f);
        float dynamicFaceRange = Math.Clamp(3.0f * speedFactor, 1.8f, 5.2f);

        float nearest = float.PositiveInfinity;
        for (int pi = 0; pi < ProbeDirections.Length; pi++)
            if (Core.WorldQuery.RaycastWorld(chest, Vector3.Transform(ProbeDirections[pi], tilt), dynamicProtectRange, out var hit)) nearest = MathF.Min(nearest, hit.Distance);

        // Probe directly in front of the face AND straight down from the head.
        float faceDist = float.PositiveInfinity;
        if (Core.WorldQuery.RaycastWorld(headPos, faceForward, dynamicFaceRange, out var faceHit)) faceDist = faceHit.Distance;
        float headDownDist = float.PositiveInfinity;
        if (Core.WorldQuery.RaycastWorld(headPos, -up, dynamicProtectRange, out var downHit)) headDownDist = downHit.Distance;
        nearest = MathF.Min(nearest, headDownDist);

        // Face-down angle relative to ground: > 0 means the face is angled toward the ground/impact surface.
        float faceDownAngle = Math.Clamp(Vector3.Dot(faceForward, -up), 0f, 1f);

        float front = float.PositiveInfinity;
        if (Core.WorldQuery.RaycastWorld(chest, chestForward, BraceRange, out var ahead)) front = ahead.Distance;

        state.NearestSurface = nearest;
        state.FrontSurface = front;
        state.AirFaceSurface = faceDist;

        // Protect face strongly when the face is close to a surface OR angled downward toward approaching ground at speed.
        float faceProx = float.IsFinite(faceDist) ? (1f - Math.Clamp(faceDist / dynamicFaceRange, 0f, 1f)) : 0f;
        float groundFaceThreat = float.IsFinite(headDownDist)
            ? (1f - Math.Clamp(headDownDist / dynamicFaceRange, 0f, 1f)) * Math.Clamp((faceDownAngle - 0.25f) * 1.6f, 0f, 1f)
            : 0f;
        float airFaceTarget = MathF.Min(1f, MathF.Max(faceProx * 1.75f, groundFaceThreat * 1.9f) * Math.Clamp(speed / 3.5f, 0.5f, 1.4f));

        // Wrap arms around the head when close to ground/walls from non-face-first angles.
        float protectTarget = float.IsFinite(nearest) ? (1f - Math.Clamp(nearest / dynamicProtectRange, 0f, 1f)) * 1.6f : 0f;
        protectTarget = MathF.Min(1f, protectTarget);

        // Brace with extended arms only when chest-first and not slamming face-first.
        float braceTarget = float.IsFinite(front) ? MathF.Min(1f, (1f - Math.Clamp(front / BraceRange, 0f, 1f)) * 1.6f) : 0f;
        braceTarget *= (1f - airFaceTarget * 0.85f);
        protectTarget *= (1f - MathF.Max(airFaceTarget * 0.8f, braceTarget));

        float reactEase = 1f - MathF.Exp(-dt * 12f);
        state.AirFaceGuard += (airFaceTarget - state.AirFaceGuard) * reactEase;
        state.Protect += (protectTarget - state.Protect) * reactEase;
        state.Brace += (braceTarget - state.Brace) * reactEase;

        // Give active ragdoll arms extra muscle when shielding the face or head right before impact.
        float guardStrength = MathF.Max(state.AirFaceGuard, state.Protect);
        if (guardStrength > 0.1f && rig.Has<RagdollComponent>())
        {
            ref var rd = ref rig.Get<RagdollComponent>();
            rd.Muscle = MathF.Max(rd.Muscle, FlailMuscle + 0.25f * guardStrength);
        }

        HoldDownWhileFlying(rig, state, speed, gScale);
    }

    /// <summary>Keep AirborneHold set while CoM is still flying fast; releases cleanly onto GetUpSystem once settled (never clobbering NerveSystem.HeldDown).</summary>
    private void HoldDownWhileFlying(Entity rig, FallState state, float speed, float gScale)
    {
        if (!rig.Has<HitReactionComponent>()) return;
        ref var r = ref rig.Get<HitReactionComponent>();
        if (!state.Flew)
        {
            r.AirborneHold = false;
            return;
        }
        float holdSpeed = KnockdownFlailSpeed * 0.85f * gScale;
        float releaseSpeed = GroundedSpeed * 0.75f * gScale;
        if (speed > holdSpeed)
        {
            r.AirborneHold = true;
            r.RecoveryPhase = FallRecoveryPhase.AirborneFall;
        }
        else if (speed <= releaseSpeed || state.Grounded)
        {
            r.AirborneHold = false;
            if (r.RecoveryPhase == FallRecoveryPhase.AirborneFall)
                r.RecoveryPhase = FallRecoveryPhase.GroundedDown;
        }
    }

    /// <summary>
    /// On the floor, still conscious: covers the face when a surface is right in front of it, brings the arms up round the
    /// head when one is close to it (both while something is happening: a hit, a tumble), and writhes when in pain.
    /// Out cold (a knockout), gone limp on purpose, or curled up clutching in massive pain, it does none of these.
    /// </summary>
    private void StepDown(Entity rig, FallState state, float dt)
    {
        float awake = rig.Has<RagdollComponent>() ? RagdollComponent.ConsciousFactor(rig.Get<RagdollComponent>().Consciousness) : 1f;
        bool out_ = rig.Has<KnockoutComponent>() && rig.Get<KnockoutComponent>().State is KnockoutState.Falling or KnockoutState.Out;
        bool self = rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().SelfRagdoll;
        if (out_ || self) awake = 0f;

        float head = state.HeadSurface, face = state.FaceSurface;
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        bool nearCam = eye == default || (state.PlacedRoot - eye).LengthSquared <= 16.0 * 16.0
            || (rig.Has<CombatMovementComponent>() && rig.Get<CombatMovementComponent>().PlayerControlled);
        bool probeNow = nearCam && (eye == default || (((uint)rig.Id + Timing.CurFrame) & 3u) == 0u);
        if (awake > 0f && state.Alarm > 0f && probeNow && SkeletonHierarchy.BoneMap(rig).TryGetValue("head", out var headBone))
        {
            head = float.PositiveInfinity; face = float.PositiveInfinity;
            Quaternion tilt = Upright.Tilt(CombatMovementSystem.UpOf(rig));
            var m = SkeletonHierarchy.ComputeWorldMatrix(headBone);
            var p = m.GetTranslation();
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, BoneColliderMath.ExtractRotation(m)); // the face (+Z on this rig)
            for (int pi = 0; pi < ProbeDirections.Length; pi++)
                if (Core.WorldQuery.RaycastWorld(p, Vector3.Transform(ProbeDirections[pi], tilt), HeadGuardRange, out var hit)) head = MathF.Min(head, hit.Distance);
            if (Core.WorldQuery.RaycastWorld(p, forward, FaceGuardRange, out var ahead)) face = ahead.Distance;
        }
        else if (awake <= 0f || state.Alarm <= 0f || !nearCam)
        {
            head = float.PositiveInfinity; face = float.PositiveInfinity;
        }
        state.HeadSurface = head;
        state.FaceSurface = face;

        float alarm = Math.Clamp(state.Alarm, 0f, 1f);
        float faceTarget = float.IsFinite(face) ? MathF.Min(1f, 1.6f * (1f - face / FaceGuardRange)) * alarm : 0f;
        float headTarget = float.IsFinite(head) ? MathF.Min(1f, 1.6f * (1f - head / HeadGuardRange)) * alarm * (1f - faceTarget) : 0f;
        float pain = 0f;
        bool collapsed = false;
        if (rig.Has<NerveComponent>())
        {
            var n = rig.Get<NerveComponent>();
            pain = n.InPain && !n.Unconscious ? 1f : 0f;
        }
        // Curled up in massive pain it still kicks, a little less wildly.
        float writheTarget = pain * (collapsed ? 0.7f : 1f) * (1f - MathF.Max(faceTarget, headTarget));
        float ease = 1f - MathF.Exp(-dt * 8f);
        state.FaceGuard += (faceTarget * awake - state.FaceGuard) * ease;
        state.HeadGuard += (headTarget * awake - state.HeadGuard) * ease;
        state.Writhe += (writheTarget * awake - state.Writhe) * ease;

        // Holding a wound (NerveSystem's clutch is part of the pose the motors track): the arms need the muscle for it.
        state.Clutch = rig.Has<NerveComponent>() ? rig.Get<NerveComponent>().ClutchWeight * awake : 0f;

        // Enough muscle for the poses to show on a weak, knocked-down body.
        float react = MathF.Max(state.Writhe * WritheMuscle / MathF.Max(0.05f, DownReactionMuscle), MathF.Max(state.HeadGuard, state.FaceGuard));
        react = MathF.Max(react, state.Clutch * ClutchMuscle / MathF.Max(0.05f, DownReactionMuscle));
        if (react > 0.01f && rig.Has<RagdollComponent>())
        {
            ref var ragdoll = ref rig.Get<RagdollComponent>();
            ragdoll.Muscle = MathF.Max(ragdoll.Muscle, DownReactionMuscle * react);
        }
    }

    /// <summary>A hit on a body that is down sets off the guards again.</summary>
    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        if (_states.TryGetValue(ev.Target, out var state) && state.Flailing) state.Alarm = 1f;
    }

    private static void End(FallState state)
    {
        state.Flailing = false;
        state.FastTime = 0f;
        state.Time = 0f;
        state.Protect = state.Brace = state.AirFaceGuard = 0f;
    }

    // =========================================================================================================
    // The three-pose flail animation (the ragdoll's motors track it)
    // =========================================================================================================

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayPose) return;
        if (!_states.TryGetValue(ev.RootEntity, out var state) || !state.Flailing) return;
        Entity rig = ev.RootEntity;

        // Righting itself (HitReactionSystem): the get-up pose is the target, not the reactions'.
        if (rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().Righting > 0.001f) return;
        // Fighting to stay on its feet (HitReactionSystem's stumble): its own pose, not a fall's.
        if (rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().Stumbling) return;

        if (state.Grounded)
        {
            // On the floor: only what the reactions ask for, over whatever the body was doing (its tension relaxes the rest).
            // The clutch (NerveSystem) owns the arms while it holds: the writhe pose and the arm swings give way to it.
            float free = 1f - Math.Clamp(state.Clutch, 0f, 1f);
            // In pain the legs go through the flail keys fast, kicking; the arms and trunk flail too where the clutch
            // leaves them free (the hands stay on the wound).
            if (state.Writhe > 0.001f)
            {
                BlendFlailCycle(ev, state.Time * WritheKickRate, state.Writhe * WritheLegWeight, RigPoseMath.IsLowerBody);
                if (free > 0.01f) BlendFlailCycle(ev, state.Time * 0.6f, state.Writhe * 0.6f * free, NotLegs);
            }
            if (state.HeadGuard > 0.001f) ev.Blend(ProtectPose, state.HeadGuard * free);
            if (state.FaceGuard > 0.001f) ev.Blend(FaceGuardPose, state.FaceGuard * free);
            if (state.Writhe <= 0.01f) return;
            // Writhing: uneven twisting and curling of the legs and trunk, the knees drawn up, rolling side to side; the
            // arms flail too unless they are holding the wound.
            _bones = SkeletonHierarchy.BoneMap(rig);
            float w = state.Writhe, tt = state.Time;
            Swing(rig, ev, "upper_arm.L", MathF.Sin(tt * 2.9f) * 45f * w * free);
            Swing(rig, ev, "upper_arm.R", MathF.Sin(tt * 2.4f + 2f) * 45f * w * free);
            // Kicking: each leg draws up and lashes out on its own quick, uneven beat (the feet thrash like a maniac's).
            float kL = Kick(tt * WritheKickSpeed), kR = Kick(tt * WritheKickSpeed * 0.87f + 1.9f);
            Swing(rig, ev, "thigh.L", (MathF.Sin(tt * 2.1f + 1f) * 15f + 25f + kL * 45f) * w);
            Swing(rig, ev, "thigh.R", (MathF.Sin(tt * 1.8f + 3f) * 15f + 25f + kR * 45f) * w);
            Swing(rig, ev, "shin.L", -(kL * 70f + 10f) * w);
            Swing(rig, ev, "shin.R", -(kR * 70f + 10f) * w);
            Swing(rig, ev, "spine", (MathF.Sin(tt * 1.5f) * 15f + 10f) * w);
            Twist(rig, ev, "chest", MathF.Sin(tt * 1.1f + 0.5f) * 25f * w);
            return;
        }

        float flail = MathF.Max(0f, 1f - state.Protect - state.Brace - state.AirFaceGuard);
        BlendFlailCycle(ev, state.Time, 1f);
        if (state.Protect > 0.001f) ev.Blend(ProtectPose, state.Protect);
        if (state.Brace > 0.001f) ev.Blend(BracePose, state.Brace);
        if (state.AirFaceGuard > 0.001f)
        {
            ev.Blend(FaceGuardPose, state.AirFaceGuard);
            _bones = SkeletonHierarchy.BoneMap(rig);
            // Tuck chin & pull forearms/hands tightly across the face to shield it from impending ground impact.
            float fg = state.AirFaceGuard;
            Swing(rig, ev, "head", 22f * fg);
            Swing(rig, ev, "neck", 14f * fg);
            Swing(rig, ev, "upper_arm.L", 48f * fg);
            Swing(rig, ev, "upper_arm.R", 48f * fg);
            Swing(rig, ev, "forearm.L", 62f * fg);
            Swing(rig, ev, "forearm.R", 62f * fg);
        }

        // Windmill on top of the flail pose: the arms swing round in opposite phase, the legs pedal.
        if (flail <= 0.01f) return;
        _bones = SkeletonHierarchy.BoneMap(rig);
        float t = state.Time * 7.5f, swing = flail * FlailSwing;
        if (swing <= 0.001f) return;
        Swing(rig, ev, "upper_arm.L", MathF.Sin(t) * 55f * swing);
        Swing(rig, ev, "upper_arm.R", MathF.Sin(t + MathF.PI) * 55f * swing);
        Swing(rig, ev, "thigh.L", MathF.Sin(t * 0.8f) * 25f * swing);
        Swing(rig, ev, "thigh.R", MathF.Sin(t * 0.8f + MathF.PI) * 25f * swing);
    }

    /// <summary>Which two flail keys are mixed at <paramref name="time"/> and how far between them (tests, debug).</summary>
    public (int From, int To, float T) FlailPhase(float time)
    {
        int n = FlailPoses.Length;
        float cycle = MathF.Max(0.05f, FlailCycleTime);
        float p = time / cycle;
        if (!float.IsFinite(p) || p < 0f) p = 0f;
        int from = (int)MathF.Floor(p) % n;
        float t = p - MathF.Floor(p);
        t = t * t * (3f - 2f * t); // ease in and out of every key, so the limbs reverse smoothly
        return (from, (from + 1) % n, t);
    }

    /// <summary>
    /// Lerps the working bones toward the flail cycle at <paramref name="time"/>: the two neighbouring keys, baked for this
    /// rig (their effector chains solved), mixed by the eased phase. Without a bake it falls back on the compiled poses.
    /// </summary>
    private void BlendFlailCycle(in PoseEvaluationEvent ev, float time, float weight, Func<string, bool>? mask = null)
    {
        var (from, to, t) = FlailPhase(time);
        if (ev.Baked != null)
        {
            var a = ev.Bake(FlailPoses[from]);
            var b = ev.Bake(FlailPoses[to]);
            if (a != null || b != null)
            {
                PoseBaking.BlendBaked(ev.WorkingBones, ev.Baked.Skeleton, a ?? b, b ?? a, t, weight, mask);
                return;
            }
        }
        ev.Blend(FlailPoses[from], weight * (1f - t), mask);
        ev.Blend(FlailPoses[to], weight * t, mask);
    }

    private static readonly Func<string, bool> NotLegs = b => !RigPoseMath.IsLowerBody(b);

    /// <summary>A kick's shape over its beat: drawn up (1) slowly, lashed out (0) fast, with a ragged edge.</summary>
    private static float Kick(float phase)
    {
        float p = phase / MathF.Tau;
        p -= MathF.Floor(p);
        float k = p < 0.65f ? p / 0.65f : 1f - (p - 0.65f) / 0.35f;
        return Math.Clamp(k * k * (3f - 2f * k) + 0.08f * MathF.Sin(phase * 3.7f), 0f, 1f);
    }

    /// <summary>Turns a bone about the character's up axis (+Y): a roll of the trunk from side to side.</summary>
    private void Twist(Entity rig, in PoseEvaluationEvent ev, string bone, float degrees)
    {
        if (!_bones.TryGetValue(bone, out var b)) return;
        RigPoseMath.RotateBoneInCharSpace(rig, b, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180f));
    }

    /// <summary>Turns a bone about the character's left axis (+X on this rig) by <paramref name="degrees"/>.</summary>
    private void Swing(Entity rig, in PoseEvaluationEvent ev, string bone, float degrees)
    {
        if (!_bones.TryGetValue(bone, out var b)) return;
        RigPoseMath.RotateBoneInCharSpace(rig, b, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * MathF.PI / 180f));
    }
}
