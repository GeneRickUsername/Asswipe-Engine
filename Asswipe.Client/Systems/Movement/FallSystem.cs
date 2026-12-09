using Asswipe.Shared.Components.Body;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Physics;
using Asswipe.Systems.Physics;
using Asswipe.Client.Systems.Animation;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Movement;

/// <summary>
/// Long falls. A character that has been falling fast for too long (off the edge of the arena, down a pit) turns into a
/// flailing active ragdoll that keeps its momentum, driven by a three-pose animation the ragdoll's muscles track:
/// <list type="bullet">
/// <item><see cref="FlailPose"/>: arms and legs windmilling (with a procedural swing on top) while nothing is near;</item>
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

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -51;

    public const string FlailPose = "Fall_Flail";
    public const string ProtectPose = "Fall_ProtectHead";
    public const string BracePose = "Fall_Brace";

    /// <summary>Falling faster than this (m/s)...</summary>
    public float FlailSpeed { get; set; } = 8f;
    /// <summary>...for this long (s), or falling at all for <see cref="FlailFallTime"/>, starts the flail.</summary>
    public float FlailDelay { get; set; } = 0.35f;
    /// <summary>A knocked-down body moving faster than this (m/s) is driven by the flail / protect / brace poses too.</summary>
    public float KnockdownFlailSpeed { get; set; } = 3f;
    public float FlailFallTime { get; set; } = 1.4f;
    /// <summary>Muscle of the flailing ragdoll (enough to show the poses, not to hold the body rigid).</summary>
    public float FlailMuscle { get; set; } = 0.6f;
    /// <summary>Any surface this close (m) makes the arms protect the head.</summary>
    public float ProtectRange { get; set; } = 3.5f;
    /// <summary>A surface this close (m) in front of the chest makes the arms brace.</summary>
    public float BraceRange { get; set; } = 2.5f;
    /// <summary>Pelvis height above the root when following the body (m).</summary>
    public float RootBelowPelvis { get; set; } = 0.95f;

    public sealed class FallState
    {
        public bool Flailing;
        public float FastTime;
        public float Time;
        public float Protect;
        public float Brace;
        public float NearestSurface = float.PositiveInfinity;
        public float FrontSurface = float.PositiveInfinity;
        public Vector3D<double> PlacedRoot;
    }

    private readonly Dictionary<Entity, FallState> _states = new();
    private readonly List<Entity> _scratch = new();
    private readonly QueryDescription _query = new QueryDescription().WithAll<CombatMovementComponent, RagdollComponent, TransformComponent>();
    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);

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
        foreach (var rig in _scratch)
        {
            if (!_states.TryGetValue(rig, out var state)) _states[rig] = state = new FallState();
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
            // Slammed into something (a high-speed hit, or anything mid air roll): the ragdoll takes it, then it gets
            // up by itself or rolls out (the quick get-up).
            rig.Get<CombatMovementComponent>().Crashed = false;
            if (!dead && ragdoll.Mode == RagdollMode.Animated) { StartFlail(rig, move.CrashVelocity); return; }
        }
        float down = -move.Velocity.Y;
        state.FastTime = !move.Grounded && down > FlailSpeed ? state.FastTime + dt : 0f;
        // Any knockdown that sends the body flying (a launch, a big hit, a fall off a ledge mid-ragdoll) is driven by the
        // same three poses while it moves fast (Overgrowth's active ragdoll: flail in the open, curl up near a surface,
        // brace against one in front). A ragdoll gone limp on purpose (the ragdoll key) stays limp.
        if (!dead && ragdoll.Mode == RagdollMode.Active && rig.Has<HitReactionComponent>())
        {
            var r = rig.Get<HitReactionComponent>();
            if (r.KnockedDown && !r.SelfRagdoll && _ragdolls.RootBodySpeed(rig) > KnockdownFlailSpeed)
            {
                state.Flailing = true;
                state.Time = 0f;
                state.Protect = state.Brace = 0f;
                state.PlacedRoot = rig.Get<TransformComponent>().Position;
            }
            return;
        }
        if (move.Grounded || dead || ragdoll.Mode != RagdollMode.Animated) return;
        if (state.FastTime < FlailDelay && move.FallTime < FlailFallTime) return;

        // Go: the ragdoll takes over with the character's momentum.
        StartFlail(rig, move.Velocity);
    }

    /// <summary>
    /// Throws the character into the flailing fall now, moving at <paramref name="velocity"/> (long falls start it by
    /// themselves; launches and explosions can call it). Returns false when it cannot ragdoll.
    /// </summary>
    public bool StartFlail(Entity rig, Vector3 velocity)
    {
        if (!_states.TryGetValue(rig, out var state)) _states[rig] = state = new FallState();
        if (!_reactions.KnockDown(rig, FlailMuscle)) return false;
        _ragdolls.QueueVelocity(rig, velocity);
        state.Flailing = true;
        state.Time = 0f;
        state.Protect = state.Brace = 0f;
        state.PlacedRoot = rig.Get<TransformComponent>().Position;
        if (rig.Has<HitReactionComponent>()) rig.Get<HitReactionComponent>().HeldDown = true;
        return true;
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
                r.KnockedDown = false; r.HeldDown = false; r.StillTime = 0f;
                if (rig.Has<RagdollComponent>())
                {
                    ref var rd = ref rig.Get<RagdollComponent>();
                    rd.Muscle = r.RestoreMuscle; rd.Balance = r.RestoreBalance; rd.PoseMatch = r.RestorePoseMatch;
                }
            }
            End(state);
            return;
        }
        if (!knockedDown || mode is not (RagdollMode.Active or RagdollMode.Limp)) { End(state); return; }

        state.Time += dt;
        if (!_ragdolls.TryGetRootBodyPose(rig, out var pelvis, out _)) return;
        float speed = _ragdolls.RootBodySpeed(rig);

        // Follow the body down with the root (camera, kill height, get-up spot).
        Vector3 p = pelvis.ToFloat();
        float rootY = p.Y - RootBelowPelvis;
        if (Core.WorldQuery.RaycastWorld(p, -Vector3.UnitY, RootBelowPelvis + 0.3f, out var floor)) rootY = p.Y - floor.Distance;
        transform.Position = new Vector3D<double>(p.X, rootY, p.Z);
        state.PlacedRoot = transform.Position;
        if (!rig.Has<TransformDirtyComponent>()) AddComponent(rig, new TransformDirtyComponent());

        // What is near: anything (protect the head), and in front of the chest (brace).
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        Vector3 chest = p, chestForward = Vector3.UnitZ;
        if (_bones.TryGetValue("chest", out var chestBone))
        {
            var m = SkeletonHierarchy.ComputeWorldMatrix(chestBone);
            chest = m.GetTranslation().ToFloat();
            chestForward = Vector3.Transform(Vector3.UnitZ, BoneColliderMath.ExtractRotation(m)); // +Z is forward on this rig
        }
        float nearest = float.PositiveInfinity;
        foreach (var dir in ProbeDirections)
            if (Core.WorldQuery.RaycastWorld(chest, dir, ProtectRange, out var hit)) nearest = MathF.Min(nearest, hit.Distance);
        float front = float.PositiveInfinity;
        if (Core.WorldQuery.RaycastWorld(chest, chestForward, BraceRange, out var ahead)) front = ahead.Distance;
        // (Face-first onto the floor counts too: the chest then faces down, so the front ray finds the ground.)
        state.NearestSurface = nearest;
        state.FrontSurface = front;

        float protectTarget = float.IsFinite(nearest) ? 1f - Math.Clamp(nearest / ProtectRange, 0f, 1f) : 0f;
        float braceTarget = float.IsFinite(front) ? 1f - Math.Clamp(front / BraceRange, 0f, 1f) : 0f;
        protectTarget = MathF.Min(1f, protectTarget * 1.6f);
        braceTarget = MathF.Min(1f, braceTarget * 1.8f);
        if (braceTarget > 0f) protectTarget *= 1f - braceTarget;
        state.Protect += (protectTarget - state.Protect) * (1f - MathF.Exp(-dt * 10f));
        state.Brace += (braceTarget - state.Brace) * (1f - MathF.Exp(-dt * 10f));

        // Keep it down while it is still falling; on the floor, HitReactionSystem decides when it gets up.
        if (rig.Has<HitReactionComponent>())
        {
            ref var r = ref rig.Get<HitReactionComponent>();
            if (speed > 2.5f) r.HeldDown = true;
            // Without nerves nothing else lets go of it: once it has slowed down, the usual get-up rules apply.
            else if (speed < 1f && !rig.Has<Asswipe.Shared.Components.Body.NerveComponent>()) r.HeldDown = false;
        }
    }

    private static void End(FallState state)
    {
        state.Flailing = false;
        state.FastTime = 0f;
        state.Time = 0f;
        state.Protect = state.Brace = 0f;
    }

    // =========================================================================================================
    // The three-pose flail animation (the ragdoll's motors track it)
    // =========================================================================================================

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.Overlay) return;
        if (!_states.TryGetValue(ev.RootEntity, out var state) || !state.Flailing) return;
        Entity rig = ev.RootEntity;

        float flail = MathF.Max(0f, 1f - state.Protect - state.Brace);
        if (ev.Poses.TryGet(FlailPose, out var flailPose)) PoseMath.BlendPoseIntoWorking(ev.WorkingBones, flailPose, 1f);
        if (state.Protect > 0.001f && ev.Poses.TryGet(ProtectPose, out var protect)) PoseMath.BlendPoseIntoWorking(ev.WorkingBones, protect, state.Protect);
        if (state.Brace > 0.001f && ev.Poses.TryGet(BracePose, out var brace)) PoseMath.BlendPoseIntoWorking(ev.WorkingBones, brace, state.Brace);

        // Windmill on top of the flail pose: the arms swing round in opposite phase, the legs pedal.
        if (flail <= 0.01f) return;
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        float t = state.Time * 7.5f;
        Swing(rig, ev, "upper_arm.L", MathF.Sin(t) * 55f * flail);
        Swing(rig, ev, "upper_arm.R", MathF.Sin(t + MathF.PI) * 55f * flail);
        Swing(rig, ev, "thigh.L", MathF.Sin(t * 0.8f) * 25f * flail);
        Swing(rig, ev, "thigh.R", MathF.Sin(t * 0.8f + MathF.PI) * 25f * flail);
    }

    /// <summary>Turns a bone about the character's left axis (+X on this rig) by <paramref name="degrees"/>.</summary>
    private void Swing(Entity rig, in PoseEvaluationEvent ev, string bone, float degrees)
    {
        if (!_bones.TryGetValue(bone, out var b)) return;
        RigPoseMath.RotateBoneInCharSpace(rig, b, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * MathF.PI / 180f));
    }
}
