using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Physics;
using Asswipe.Systems.Physics;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Getting back up. A knocked-down body (HitReactionSystem keeps it down) lies there until it is still, then rights itself
/// with its own muscles (rolls over, gets its arms and knees under it, pushes up) and blends back to animation through the
/// face-down or face-up get-up. A body too weak to stand struggles instead, and falls back until its legs will take it.
/// Every tunable is in <see cref="GetUpConfigComponent"/>.
/// </summary>
public sealed class GetUpSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private FloatMovementSystem _floating = default!;

    public static GetUpConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<GetUpConfigComponent>() ? e.Get<GetUpConfigComponent>() : new GetUpConfigComponent();

    /// <summary>One frame of a downed body that is not stumbling or limp on purpose: its muscle settles to a resting tone, then it
    /// gets up (quick, on request), struggles (too weak to stand) or rights itself and gets up.</summary>
    public void StepDown(Entity entity, ref HitReactionComponent reaction, ref RagdollComponent ragdoll, float dt)
    {
        var cfg = Config(entity);
        // Muscle comes back while lying there (dazed -> bracing), which also damps the tumble, but only up to a resting
        // tone: the pose the motors track while down is still the standing one underneath (the down reactions, the clutch and
        // the self-righting raise it themselves for their own poses), and full muscle toward it held the body stiff as a
        // plank on the floor, arms up in the guard.
        float tone = MathF.Min(reaction.RestoreMuscle, cfg.DownRestingMuscle);
        if (ragdoll.Muscle < tone) ragdoll.Muscle = MathF.Min(tone, ragdoll.Muscle + dt * 0.25f);
        else ragdoll.Muscle = MathF.Max(tone, ragdoll.Muscle - dt * 0.5f);

        float rootSpeed = _ragdolls.RootBodySpeed(entity);
        reaction.StillTime = rootSpeed < 0.3f ? reaction.StillTime + dt : 0f;
        // Held down by the nerves (fainted, collapsed under pain): no getting up, quick or not, until they let go.
        if (reaction.HeldDown) { reaction.DownTime = 0f; return; }

        // In water there is no floor to push off from: it starts to swim as soon as the water has slowed it.
        if (reaction.DownTime >= cfg.SwimDelay && rootSpeed < cfg.SwimMaxSpeed && AbleToStand(entity) && _ragdolls.Afloat(entity)
            && _ragdolls.TryGetRootBodyPose(entity, out var floats, out _) && !Core.WorldQuery.RaycastWorld(floats, -CombatMovementSystem.UpOf(entity), cfg.SwimOverFloor, out _))
        {
            GetUp(entity, ref reaction, cfg.LimpRecoverySeconds, intoCrouch: true);
            return;
        }

        // Overgrowth: the roll key, jump or a movement key pops a knocked-down character straight back up and rolls it clear,
        // once it has been down a moment and is no longer tumbling hard.
        if (entity.Has<CombatMovementComponent>())
        {
            ref var move = ref entity.Get<CombatMovementComponent>();
            // Hurt, it takes longer to scramble up, and a body too weak (bad legs, pain, shock) can't spring up at all.
            float strong = StandingStrength(entity);
            float delay = move.QuickGetUpDelay / MathF.Max(0.4f, strong);
            if (move.GetUpRequested && strong >= cfg.QuickGetUpMinStrength && reaction.DownTime >= delay && rootSpeed < cfg.QuickGetUpMaxSpeed)
            {
                move.GetUpRequested = false;
                move.PendingRoll = true;
                GetUp(entity, ref reaction, cfg.QuickRecoverySeconds);
                return;
            }
        }

        // Too weak to stand (the legs or the pain), Euphoria-style: it doesn't lie there like a corpse, it tries. Every so
        // often it rights itself as far as it can (rolls, gets its arms under it, pushes up) and sinks back when the legs
        // won't take it, then rests and tries again. Once it can stand, the next try carries on into the get-up.
        bool able = AbleToStand(entity);
        if (reaction.Struggling || (!able && reaction.RightingTime <= 0f))
        {
            if (!reaction.Struggling)
            {
                reaction.StruggleRest -= dt;
                if (!cfg.Struggle || reaction.StillTime < reaction.GetUpDelay || reaction.StruggleRest > 0f || !entity.Has<CombatMovementComponent>()
                    || StandingStrength(entity) < cfg.StruggleMinStrength)
                {
                    reaction.StillTime = MathF.Min(reaction.StillTime, reaction.GetUpDelay);
                    reaction.DownTime = MathF.Min(reaction.DownTime, 4f);
                    return;
                }
                reaction.Struggling = true;
                reaction.RightingTime = 0f;
                Struggles++;
            }
            StepRighting(entity, ref reaction, ref ragdoll, dt);
            if (reaction.RightingTime < cfg.StruggleSeconds) return;
            if (able) { reaction.Struggling = false; GetUp(entity, ref reaction, cfg.RightedRecoverySeconds); return; }
            // It didn't make it: back down, a breather, and again.
            StruggleFails++;
            reaction.Struggling = false;
            reaction.RightingTime = 0f;
            reaction.Righting = 0f;
            reaction.RightingRoll = false;
            _rightingBase.Remove(entity);
            reaction.StillTime = 0f;
            reaction.StruggleRest = cfg.StruggleRestMin + (cfg.StruggleRestMax - cfg.StruggleRestMin) * Random.Shared.NextSingle();
            return;
        }

        if (reaction.StillTime >= reaction.GetUpDelay || reaction.DownTime > 8f || reaction.RightingTime > 0f)
        {
            // First the body rights itself with its own muscles (rolls over, gets its arms and knees under it, pushes up),
            // so the get-up starts from where it really is instead of blending up off the floor.
            if (cfg.SelfRighting && reaction.RightingTime < cfg.RightingSeconds && entity.Has<CombatMovementComponent>())
            {
                StepRighting(entity, ref reaction, ref ragdoll, dt);
                return;
            }
            GetUp(entity, ref reaction, reaction.RightingTime > 0f ? cfg.RightedRecoverySeconds : cfg.RecoverySeconds);
        }
    }

    /// <summary>Legs × motor gain a body needs to try getting up (above BalanceSystem's collapse line, with a margin).</summary>

    private bool AbleToStand(Entity entity) => StandingStrength(entity) >= Config(entity).GetUpMinStrength;

    /// <summary>What the body has to stand with: the legs it can stand on (mostly the better one: it gets up and limps on
    /// one good leg) times the pain's motor gain. Without legs, the arms it comes up on to crawl.</summary>
    public static float StandingStrength(Entity entity) => LegsComponent.Standing(entity).Count > 0
        ? LegsComponent.Strength(entity) * LimbConditionComponent.GainOf(entity)
        : 0.5f * (LimbConditionComponent.StrengthOf(entity, Limb.ArmL) + LimbConditionComponent.StrengthOf(entity, Limb.ArmR));

    /// <summary>
    /// The struggle of a body too weak to get up: on, the least strength that still tries (below it, it lies still), how
    /// long each try lasts (s) and the rest between tries (s, at random in the range).
    /// </summary>
    /// <summary>Tries to get up by a body too weak to, and the ones that failed (tests, debug).</summary>
    public int Struggles { get; private set; }
    public int StruggleFails { get; private set; }

    /// <summary>Self-righting before a get-up: on, how long it takes, the muscle it rights with, the roll's spin (rad/s),
    /// the push-off (m/s² at full muscle), the share of face-up bodies that roll onto their front first, and the blend
    /// into the get-up after it (shorter: the body is already in the get-up's pose).</summary>

    /// <summary>How high (m) the push-off lifts the chest off where it lay: onto the elbows face up, hands and knees face down.</summary>

    private readonly Dictionary<Entity, double> _rightingBase = new();
    /// <summary>Self-rightings so far (tests): rolled over first, and in all.</summary>
    public int Rightings { get; private set; }
    public int RollOvers { get; private set; }

    private static readonly string[] TrunkBones = { "hips", "spine", "chest" };

    private void StepRighting(Entity entity, ref HitReactionComponent reaction, ref RagdollComponent ragdoll, float dt)
    {
        var cfg = Config(entity);
        Vector3 up = entity.Has<TransformComponent>() ? Vector3.Normalize(Vector3.Transform(Vector3.UnitY, entity.Get<TransformComponent>().Rotation)) : Vector3.UnitY;
        if (reaction.RightingTime <= 0f)
        {
            Rightings++;
            reaction.RightingKind = TryLyingFacing(entity, up, out var kind, out _) ? kind : GetUpKind.FaceDown;
            // Face up, it may roll over onto its front to come up from hands and knees.
            reaction.RightingRoll = reaction.RightingKind == GetUpKind.FaceUp && Random.Shared.NextSingle() < cfg.RollOverChance;
            if (reaction.RightingRoll) { reaction.RightingKind = GetUpKind.FaceDown; RollOvers++; }
        }
        reaction.RightingTime += dt;
        float t = reaction.RightingTime;
        float w = Math.Clamp(t / 0.35f, 0f, 1f);
        reaction.Righting = w * w * (3f - 2f * w);
        // The muscles take hold (as much as the body's state allows). Struggling, the legs give out under it: it gets
        // part of the way up and no further.
        float gain = LimbConditionComponent.GainOf(entity);
        if (reaction.Struggling) gain *= Math.Clamp(StandingStrength(entity) / MathF.Max(0.05f, cfg.GetUpMinStrength), 0.35f, 1f);
        ragdoll.Muscle = MathF.Max(ragdoll.Muscle, cfg.RightingMuscle * gain * reaction.Righting);

        // The roll: the trunk turns over about its own length.
        if (reaction.RightingRoll && t < 0.45f && _ragdolls.TryGetDynamicBody(entity, "hips", out _, out var hips)
            && _ragdolls.TryGetDynamicBody(entity, "chest", out _, out var chest))
        {
            Vector3 axis = (chest - hips).ToFloat();
            if (axis.LengthSquared() > 1e-4f)
            {
                axis = Vector3.Normalize(axis);
                Vector3 spin = axis * (cfg.RightingRollSpeed * gain * dt / 0.45f);
                foreach (var b in TrunkBones) _ragdolls.AddBodyVelocity(entity, b, Vector3.Zero, spin);
            }
        }
        // The push-off: arms (and knees) under it, the trunk comes up off the floor. A lift toward a height over where the
        // chest lay, carrying its own weight (gravity) plus cfg.PushOffAcceleration of drive, as strong as the body's muscle.
        if (_ragdolls.TryGetDynamicBody(entity, "chest", out _, out var chestAt))
        {
            double height = Vector3D.Dot(chestAt, up.ToDouble());
            if (t <= 0.35f || !_rightingBase.ContainsKey(entity)) _rightingBase[entity] = height;
            if (t > 0.35f)
            {
                bool faceUp = reaction.RightingKind == GetUpKind.FaceUp;
                float lift = cfg.RightingLift * (faceUp ? 0.7f : 1f);
                float rise = (float)(height - _rightingBase[entity]);
                _ragdolls.TryGetBodyVelocity(entity, "chest", out var vel);
                float wantSpeed = Math.Clamp((lift - rise) * 6f, -0.5f, 1.2f);
                float accel = 9.81f + Math.Clamp((wantSpeed - Vector3.Dot(vel, up)) * 12f, -cfg.PushOffAcceleration, cfg.PushOffAcceleration);
                float dv = MathF.Max(0f, accel) * gain * reaction.Righting * dt;
                _ragdolls.AddBodyVelocity(entity, "chest", up * dv, Vector3.Zero);
                _ragdolls.AddBodyVelocity(entity, "spine", up * (dv * 0.7f), Vector3.Zero);
                if (!faceUp) _ragdolls.AddBodyVelocity(entity, "hips", up * (dv * 0.6f), Vector3.Zero);
            }
        }
    }

    /// <summary>Root body speed (m/s) under which a quick get-up is allowed.</summary>
    /// <summary>Legs × motor gain (LimbConditionComponent) needed for the quick get-up; weaker, it waits for the slow one.</summary>
    /// <summary>Blend back to animation for a quick get-up (a normal get-up takes 0.7 s).</summary>

    /// <summary>
    /// Up out of a ragdoll it went into on purpose: straight into the crouch that the crouch key uses, which then stands up, stays
    /// down or moves off as the keys say. In the air or without gravity it goes on flying instead. A body that can't spring up
    /// (out cold, held down by pain, too weak) stops being limp and gets up the way any other downed body does.
    /// </summary>
    /// <remarks>Do not use <paramref name="reaction"/> after this returns: the entity may have moved storage.</remarks>
    public void GetUpFromLimp(Entity entity, ref HitReactionComponent reaction)
    {
        reaction.SelfRagdoll = false;
        var cfg = Config(entity);
        if (reaction.HeldDown || !InTheAir(entity) && StandingStrength(entity) < cfg.QuickGetUpMinStrength) return;
        GetUp(entity, ref reaction, cfg.LimpRecoverySeconds, intoCrouch: true);
    }

    /// <summary>Its pelvis is too far over the floor for it to lie there, or nothing pulls on it.</summary>
    private bool InTheAir(Entity entity) => _ragdolls.TryGetRootBodyPose(entity, out var pelvis, out _) && InTheAir(entity, pelvis, CombatMovementSystem.UpOf(entity), out _);

    /// <summary><paramref name="below"/> is how far under the pelvis the character's root belongs: on the floor, if that is near.</summary>
    private bool InTheAir(Entity entity, in Vector3D<double> pelvis, Vector3 up, out float below)
    {
        bool floorBelow = Core.WorldQuery.RaycastWorld(pelvis, -up, RootBelowPelvis + 0.3f, out var floor);
        below = floorBelow ? MathF.Min(RootBelowPelvis, floor.Distance) : RootBelowPelvis;
        return !floorBelow || floor.Distance > LyingPelvisHeight || _floating.Weightless(entity, pelvis);
    }

    /// <summary>Moves the character to where its pelvis landed and blends back to animation. <paramref name="intoCrouch"/>: without
    /// the face-down or face-up get-up, and keeping its speed.</summary>
    /// <remarks>Do not use <paramref name="reaction"/> after this returns: the entity may have moved storage.</remarks>
    public void GetUp(Entity entity, ref HitReactionComponent reaction, float recoverySeconds = GetUpConfigComponent.DefaultRecoverySeconds, bool intoCrouch = false)
    {
        var cfg = Config(entity);
        bool quick = !intoCrouch && recoverySeconds <= cfg.QuickRecoverySeconds + 1e-3f;
        GetUpKind kind = GetUpKind.None;
        reaction.KnockedDown = false;
        reaction.RightingTime = 0f;
        reaction.Righting = 0f;
        reaction.RightingRoll = false;
        reaction.Struggling = false;
        _rightingBase.Remove(entity);
        reaction.SelfRagdoll = false;
        reaction.StillTime = 0f;

        // Ragdolled in mid-air, it gets up in mid-air: the flight carries on instead of stopping dead.
        bool airborne = false;
        Vector3 flight = Vector3.Zero;

        if (_ragdolls.TryGetRootBodyPose(entity, out var pelvis, out _) &&
            _ragdolls.Instances.TryGetValue(entity, out var instance) && instance.RootSlot >= 0 && entity.Has<TransformComponent>())
        {
            var rootSlot = instance.Slots[instance.RootSlot];
            var bone = rootSlot.Bone;
            var boneWorld = SkeletonHierarchy.ComputeWorldMatrix(bone);
            var head = boneWorld.GetTranslation();
            var headRot = BoneColliderMath.ExtractRotation(boneWorld);

            ref var transform = ref entity.Get<TransformComponent>();
            var rootWorld = SkeletonHierarchy.ComputeWorldMatrix(entity);
            Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, BoneColliderMath.ExtractRotation(rootWorld)));
            airborne = InTheAir(entity, pelvis, up, out float below);
            flight = _ragdolls.RootBodyVelocity(entity);
            // The root has to follow the body up (or down) too, not only along the ground.
            transform.Position += (pelvis - rootWorld.GetTranslation()) - (up * below).ToDouble();
            // Which way it lies picks the get-up key, and the body turns to line up with it: face down it faces the way its
            // head points (up from hands and knees), face up the way its feet point (sitting up toward them).
            if (!quick && !airborne && TryLyingFacing(entity, up, out kind, out Vector3 heading))
            {
                Quaternion parentRot = Quaternion.Normalize(BoneColliderMath.ExtractRotation(rootWorld) * Quaternion.Inverse(Quaternion.Normalize(transform.Rotation)));
                float yaw = CombatMovementSystem.YawOf(up, heading);
                transform.Rotation = Quaternion.Normalize(Quaternion.Inverse(parentRot) * CombatMovementSystem.Orientation(up, yaw));
                if (entity.Has<CombatMovementComponent>()) entity.Get<CombatMovementComponent>().Yaw = yaw;
            }
            if (!entity.Has<TransformDirtyComponent>()) AddComponent(entity, new TransformDirtyComponent());

            // Keep the pelvis where it lies for the recovery snapshot: its local offset compensates the root move.
            RagdollPoseWritebackSystem.WriteBoneWorld(bone, head, headRot);
        }

        float muscle = reaction.RestoreMuscle, balance = reaction.RestoreBalance, poseMatch = reaction.RestorePoseMatch;
        _ragdolls.ExitRagdoll(entity, recoverySeconds); // may restructure the entity: re-fetch components below
        // Not a glide back to idle: the snapshot of where the body lies blends into the crouch, which holds until the snapshot
        // has blended in, then the crouch spring stands the body up (the 13-keyframe set has no prone or duck stage).
        if (entity.Has<CombatMovementComponent>())
        {
            ref var move = ref entity.Get<CombatMovementComponent>();
            MovementManeuvers.BeginGetUp(ref move, quick || intoCrouch || airborne, recoverySeconds, kind);
            if (airborne) MovementManeuvers.CarryFlight(ref move, flight);
            else if (intoCrouch) MovementManeuvers.IntoCrouch(ref move, recoverySeconds * cfg.LimpCrouchShare, Upright.Level(flight, CombatMovementSystem.UpOf(entity)));
        }
        if (entity.Has<RagdollComponent>())
        {
            ref var ragdoll = ref entity.Get<RagdollComponent>();
            ragdoll.Muscle = muscle;
            ragdoll.Balance = balance;
            ragdoll.PoseMatch = poseMatch;
        }
    }

    /// <summary>A pelvis this far (m) over the floor or less is lying, sitting or kneeling on it; higher, the body is in the air.</summary>
    private const float LyingPelvisHeight = 0.6f;
    /// <summary>Pelvis height above the root of a body getting up in the air (m).</summary>
    private const float RootBelowPelvis = 0.95f;

    /// <summary>The get-up picked last (tests, debug).</summary>
    public GetUpKind LastGetUpKind { get; private set; }

    /// <summary>
    /// How the ragdoll lies: the pelvis' front (from the hip sockets and the spine) toward the floor is face down, toward the
    /// sky face up. <paramref name="heading"/> is the ground direction the body should face to get up that way.
    /// </summary>
    public bool TryLyingFacing(Entity rig, Vector3 up, out GetUpKind kind, out Vector3 heading)
    {
        kind = GetUpKind.None; heading = Vector3.Zero;
        _boneLookup = SkeletonHierarchy.BoneMap(rig);
        if (!_boneLookup.TryGetValue("hips", out var hips) || !_boneLookup.TryGetValue("thigh.L", out var thighL)
            || !_boneLookup.TryGetValue("thigh.R", out var thighR)) return false;
        Entity upper = _boneLookup.TryGetValue("chest", out var c) ? c : _boneLookup.TryGetValue("spine", out var sp) ? sp : Entity.Null;
        if (upper == Entity.Null) return false;
        Vector3 Between(Entity a, Entity b) => (SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation() - SkeletonHierarchy.ComputeWorldMatrix(a).GetTranslation()).ToFloat();
        Vector3 left = Between(thighR, thighL);
        Vector3 along = Between(hips, upper);
        if (left.LengthSquared() < 1e-6f || along.LengthSquared() < 1e-6f) return false;
        // Rig frame: +X left, +Y up, +Z front, so front = left x up.
        Vector3 front = Vector3.Normalize(Vector3.Cross(Vector3.Normalize(left), Vector3.Normalize(along)));
        kind = Vector3.Dot(front, up) < 0f ? GetUpKind.FaceDown : GetUpKind.FaceUp;
        Vector3 headward = along - up * Vector3.Dot(along, up);
        if (headward.LengthSquared() < 1e-6f) headward = front - up * Vector3.Dot(front, up); // sitting/kneeling upright
        if (headward.LengthSquared() < 1e-6f) return false;
        headward = Vector3.Normalize(headward);
        heading = kind == GetUpKind.FaceDown ? headward : -headward;
        LastGetUpKind = kind;
        return true;
    }

    private Dictionary<string, Entity> _boneLookup = new(StringComparer.Ordinal);  // the shared per-rig map (SkeletonHierarchy.BoneMap): read only
}
