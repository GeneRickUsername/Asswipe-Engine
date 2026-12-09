using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Movement;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Turns <see cref="CharacterHitEvent"/>s into the cheapest reaction that sells them (Overgrowth-style selective physics),
/// with one rule set for the player and every enemy (<see cref="HitReactionRules"/>):
/// <list type="number">
/// <item><b>Flinch</b> (normal hits): a damped spring rotation on the hit bone and two parents, added in the Overlay stage of
/// the pose pipeline. No physics bodies; costs a few quaternion multiplies per frame per flinching rig.</item>
/// <item><b>Partial</b> (heavy hits): the hit limb or spine chain (1-3 bodies on a kinematic anchor) is simulated for
/// <see cref="PartialSeconds"/> with strong muscles towards the animation, and the impulse lands on the hit body.</item>
/// <item><b>Knockdown</b> (above the knockdown threshold, Knockdown/Launch flags, or accumulated stagger): whole-body active
/// ragdoll with weak muscle that recovers; once the body lies still for <see cref="HitReactionComponent.GetUpDelay"/>, the
/// character is moved to where the pelvis landed and blends back into its animation.</item>
/// <item><b>Limp</b> (lethal): whole-body ragdoll with no muscle, kept.</item>
/// </list>
/// <para>Budget: <see cref="MaxDynamicBodies"/>, <see cref="MaxKnockdowns"/> and <see cref="MaxPartials"/> bound the physics
/// cost. A request that would exceed them is downgraded (knockdown -> partial -> flinch); lethal hits always ragdoll, and
/// the player's own reactions are only limited by the body cap.</para>
/// Runs at Main / -55 (before AnimationEvaluationSystem, whose Overlay stage applies the flinch springs).
/// </summary>
public sealed class HitReactionSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -55;

    /// <summary>Hard cap on dynamic ragdoll bodies in the world.</summary>
    public int MaxDynamicBodies { get; set; } = 90;
    /// <summary>Whole-body knockdowns at once (limp corpses not counted).</summary>
    public int MaxKnockdowns { get; set; } = 4;
    /// <summary>Partial chain reactions at once.</summary>
    public int MaxPartials { get; set; } = 8;
    /// <summary>How long a partial reaction is simulated (s) before handing back to animation.</summary>
    public float PartialSeconds { get; set; } = 0.55f;

    /// <summary>Flinch spring frequency (Hz) and damping ratio.</summary>
    public float FlinchFrequency { get; set; } = 4.5f;
    public float FlinchDamping { get; set; } = 0.45f;
    /// <summary>Angular velocity (rad/s) per N·s of impulse (perpendicular lever), before <see cref="HitReactionComponent.FlinchStrength"/>.</summary>
    public float FlinchGain { get; set; } = 0.7f;

    /// <summary>Last decisions (tests, console, profiler).</summary>
    public readonly List<(Entity Target, HitReactionDecision Decision, HitReactionTier Applied)> RecentDecisions = new();

    /// <summary>
    /// Seconds over which a hit's angular push is fed into the flinch spring. A hit used to set the spring's velocity in one
    /// frame, so the struck bone jumped by up to the whole clamp at once; fed in over this time it accelerates into the
    /// reaction, and a second hit adds to whatever the spring is doing (blending from the current reaction).
    /// </summary>
    public float FlinchRampTime { get; set; } = 0.08f;

    private struct FlinchBone
    {
        public Vector3 Angle;    // raw spring state (radians, bone-local axis-angle)
        public Vector3 Velocity;
        public Vector3 Push;     // angular velocity still to be fed in
    }

    private sealed class Flinch
    {
        public readonly Dictionary<string, FlinchBone> Bones = new(StringComparer.Ordinal);
        public float MaxRadians;
    }

    /// <summary>Soft limit: the shown rotation approaches <paramref name="max"/> smoothly instead of being clipped to it.</summary>
    private static Vector3 SoftLimit(Vector3 angle, float max)
    {
        float len = angle.Length();
        if (len < 1e-6f || max <= 0f) return angle;
        return angle * (max * MathF.Tanh(len / max) / len);
    }

    private readonly Dictionary<Entity, Flinch> _flinches = new();
    private readonly List<Entity> _scratch = new();
    private readonly Dictionary<(Entity, string), float> _flinchPeaks = new();
    private readonly QueryDescription _reactQuery = new QueryDescription().WithAll<HitReactionComponent>();

    /// <summary>Rigs with an active flinch spring.</summary>
    public int FlinchingRigs => _flinches.Count;

    // =========================================================================================================
    // Entry points
    // =========================================================================================================

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev) => React(ev);

    /// <summary>Decides and starts the reaction to one hit. Returns the tier actually applied.</summary>
    public HitReactionTier React(in CharacterHitEvent hit)
    {
        Entity target = hit.Target;
        if (!SkeletonHierarchy.IsAlive(target)) return HitReactionTier.None;

        // All structural changes before any component ref is taken (adding a component moves the entity's storage).
        if (!target.Has<HitReactionComponent>()) AddComponent(target, new HitReactionComponent());
        if (!target.Has<AnimationComponent>() && !target.Has<Asswipe.Shared.Components.IK.ProceduralLocomotionComponent>())
            AddComponent(target, new AnimationComponent()); // the flinch Overlay stage needs the rig to be evaluated
        if (target.Has<RagdollComponent>() && !target.Has<AnimationFightComponent>())
            AddComponent(target, new AnimationFightComponent()); // ragdoll recovery snapshots blend through it

        ref var reaction = ref target.Get<HitReactionComponent>();
        var decision = HitReactionRules.Classify(reaction, hit.Impulse, hit.Flags);
        reaction.Poise = HitReactionRules.AccumulatePoise(reaction, hit.Impulse);

        HitReactionTier tier = ApplyBudget(target, decision);
        Vector3 impulse = SafeNormalize(hit.Direction) * hit.Impulse;
        bool hasRagdoll = target.Has<RagdollComponent>();
        if (!hasRagdoll && tier >= HitReactionTier.Partial) tier = HitReactionTier.Flinch;

        var mode = hasRagdoll ? target.Get<RagdollComponent>().Mode : RagdollMode.Animated;
        if (mode is RagdollMode.Active or RagdollMode.Limp && tier != HitReactionTier.Limp)
        {
            // Already on the floor / flying: just push the body that was hit.
            _ragdolls.QueueImpulse(target, hit.Bone, impulse, hit.Point);
            if (reaction.KnockedDown) reaction.StillTime = 0f;
            Record(target, decision, mode == RagdollMode.Limp ? HitReactionTier.Limp : HitReactionTier.Knockdown);
            return mode == RagdollMode.Limp ? HitReactionTier.Limp : HitReactionTier.Knockdown;
        }

        switch (tier)
        {
            case HitReactionTier.Flinch:
                StartFlinch(target, hit, reaction);
                break;

            case HitReactionTier.Partial:
                if (_ragdolls.EnterPartial(target, hit.Bone, decision.ChainDepth, PartialSeconds) > 0)
                    _ragdolls.QueueImpulse(target, hit.Bone, impulse, hit.Point);
                else
                {
                    tier = HitReactionTier.Flinch;
                    StartFlinch(target, hit, reaction);
                }
                break;

            case HitReactionTier.Knockdown:
                // From a partial reaction straight into the full ragdoll: the bodies already simulated keep their state (the
                // old exit with no recovery snapped the hit limb back to the animation for one frame first).
                KnockDown(target, decision.Muscle);
                _ragdolls.QueueImpulse(target, hit.Bone, impulse, hit.Point);
                break;

            case HitReactionTier.Limp:
                reaction.Dead = true;
                reaction.KnockedDown = false;
                if (hasRagdoll)
                {
                    _ragdolls.EnterLimp(target);
                    _ragdolls.QueueImpulse(target, hit.Bone, impulse, hit.Point);
                }
                break;
        }

        Record(target, decision, tier);
        return tier;
    }

    /// <summary>
    /// Whole-body active ragdoll with weak <paramref name="muscle"/> and no balance or pose matching: the character falls,
    /// braces, and gets up once it lies still (unless <see cref="HitReactionComponent.HeldDown"/>). Pain, fainting and
    /// on-demand ragdolls use this too. Returns false when the rig has no ragdoll.
    /// </summary>
    public bool KnockDown(Entity target, float muscle)
    {
        if (!SkeletonHierarchy.IsAlive(target) || !target.Has<RagdollComponent>()) return false;
        if (!target.Has<HitReactionComponent>()) AddComponent(target, new HitReactionComponent());
        if (!target.Has<AnimationFightComponent>()) AddComponent(target, new AnimationFightComponent());
        ref var reaction = ref target.Get<HitReactionComponent>();
        if (reaction.Dead) return false;
        if (!reaction.KnockedDown)
        {
            reaction.RestoreMuscle = target.Get<RagdollComponent>().Muscle;
            reaction.RestoreBalance = target.Get<RagdollComponent>().Balance;
            reaction.RestorePoseMatch = target.Get<RagdollComponent>().PoseMatch;
        }
        _ragdolls.EnterActive(target);
        ref var ragdoll = ref target.Get<RagdollComponent>();
        ragdoll.Muscle = muscle;
        ragdoll.Balance = 0f; // falls, braces with its limbs, then gets up
        ragdoll.PoseMatch = 0f;
        reaction.KnockedDown = true;
        reaction.StillTime = 0f;
        reaction.DownTime = 0f;
        reaction.Poise = 0f;
        return true;
    }

    private void Record(Entity target, HitReactionDecision decision, HitReactionTier applied)
    {
        RecentDecisions.Add((target, decision, applied));
        if (RecentDecisions.Count > 32) RecentDecisions.RemoveAt(0);
    }

    /// <summary>Downgrades a decision that would exceed the physics budget.</summary>
    private HitReactionTier ApplyBudget(Entity target, in HitReactionDecision decision)
    {
        var tier = decision.Tier;
        if (tier == HitReactionTier.Limp) return tier; // deaths always ragdoll (bodies fall asleep once settled)

        bool player = target.Has<PlayerComponent>();
        for (int guard = 0; guard < 3; guard++)
        {
            int needed = tier switch
            {
                HitReactionTier.Knockdown => _ragdolls.BodiesFor(target),
                HitReactionTier.Partial => _ragdolls.BodiesFor(target, decision.ChainDepth),
                _ => 0
            };
            bool overBodies = needed > 0 && _ragdolls.TotalDynamicBodies + needed > MaxDynamicBodies;
            bool overCount = !player && (
                (tier == HitReactionTier.Knockdown && _ragdolls.CountInMode(RagdollMode.Active) >= MaxKnockdowns) ||
                (tier == HitReactionTier.Partial && _ragdolls.CountInMode(RagdollMode.Partial) >= MaxPartials));
            if (!overBodies && !overCount) break;
            tier = HitReactionRules.Downgrade(tier);
        }
        return tier;
    }

    // =========================================================================================================
    // Per frame: knockdown recovery, stagger decay, flinch springs
    // =========================================================================================================

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;

        _scratch.Clear();
        Core.World.Query(in _reactQuery, (Entity e) => _scratch.Add(e));
        foreach (var entity in _scratch)
        {
            ref var reaction = ref entity.Get<HitReactionComponent>();
            reaction.Poise = MathF.Max(0f, reaction.Poise - reaction.PoiseRecovery * deltaTime);
            if (reaction.KnockedDown) UpdateKnockdown(entity, ref reaction, deltaTime);
        }

        StepFlinches(deltaTime);
    }

    private void UpdateKnockdown(Entity entity, ref HitReactionComponent reaction, float dt)
    {
        if (!entity.Has<RagdollComponent>() || entity.Get<RagdollComponent>().Mode != RagdollMode.Active)
        {
            reaction.KnockedDown = false;
            return;
        }

        reaction.DownTime += dt;
        ref var ragdoll = ref entity.Get<RagdollComponent>();

        // Muscle comes back while lying there (dazed -> bracing), which also damps the tumble.
        ragdoll.Muscle = MathF.Min(reaction.RestoreMuscle, ragdoll.Muscle + dt * 0.25f);

        float rootSpeed = _ragdolls.RootBodySpeed(entity);
        reaction.StillTime = rootSpeed < 0.3f ? reaction.StillTime + dt : 0f;
        // Held down by the nerves (fainted, collapsed under pain): no getting up, quick or not, until they let go.
        if (reaction.HeldDown) { reaction.DownTime = 0f; return; }

        // Overgrowth: the roll key, jump or a movement key pops a knocked-down character straight back up and rolls it clear,
        // once it has been down a moment and is no longer tumbling hard.
        if (entity.Has<CombatMovementComponent>())
        {
            ref var move = ref entity.Get<CombatMovementComponent>();
            if (move.GetUpRequested && reaction.DownTime >= move.QuickGetUpDelay && rootSpeed < QuickGetUpMaxSpeed)
            {
                move.GetUpRequested = false;
                move.PendingRoll = true;
                GetUp(entity, ref reaction, QuickRecoverySeconds);
                return;
            }
        }

        if (reaction.StillTime >= reaction.GetUpDelay || reaction.DownTime > 8f)
            GetUp(entity, ref reaction);
    }

    /// <summary>Root body speed (m/s) under which a quick get-up is allowed.</summary>
    public const float QuickGetUpMaxSpeed = 4f;
    /// <summary>Blend back to animation for a quick get-up (a normal get-up takes 0.7 s).</summary>
    public const float QuickRecoverySeconds = 0.3f;

    /// <summary>Moves the character to where its pelvis landed (along the ground plane) and blends back to animation.</summary>
    /// <remarks>Do not use <paramref name="reaction"/> after this returns: the entity may have moved storage.</remarks>
    public void GetUp(Entity entity, ref HitReactionComponent reaction, float recoverySeconds = 0.7f)
    {
        reaction.KnockedDown = false;
        reaction.StillTime = 0f;
        reaction.Poise = 0f;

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
            Vector3 delta = (pelvis - rootWorld.GetTranslation()).ToFloat();
            Vector3 along = delta - up * Vector3.Dot(delta, up);
            transform.Position += along.ToDouble();
            if (!entity.Has<TransformDirtyComponent>()) AddComponent(entity, new TransformDirtyComponent());

            // Keep the pelvis where it lies for the recovery snapshot: its local offset compensates the root move.
            RagdollPoseWritebackSystem.WriteBoneWorld(bone, head, headRot);
        }

        float muscle = reaction.RestoreMuscle, balance = reaction.RestoreBalance, poseMatch = reaction.RestorePoseMatch;
        bool quick = recoverySeconds <= QuickRecoverySeconds + 1e-3f;
        _ragdolls.ExitRagdoll(entity, recoverySeconds); // may restructure the entity: re-fetch components below
        // Not a glide back to idle: the snapshot of where the body lies blends into the crouch, which holds until the snapshot
        // has blended in, then the crouch spring stands the body up (the 13-keyframe set has no prone or duck stage).
        if (entity.Has<CombatMovementComponent>())
            CombatMovementSystem.BeginGetUp(ref entity.Get<CombatMovementComponent>(), quick, recoverySeconds);
        if (entity.Has<RagdollComponent>())
        {
            ref var ragdoll = ref entity.Get<RagdollComponent>();
            ragdoll.Muscle = muscle;
            ragdoll.Balance = balance;
            ragdoll.PoseMatch = poseMatch;
        }
    }

    /// <summary>Revives a limp character (respawn, editor reset).</summary>
    public void Revive(Entity entity)
    {
        if (!entity.Has<HitReactionComponent>()) return;
        ref var reaction = ref entity.Get<HitReactionComponent>();
        reaction.Dead = false;
        reaction.KnockedDown = false;
        reaction.Poise = 0f;
        _ragdolls.ExitRagdoll(entity, 0.4f);
    }

    // =========================================================================================================
    // Flinch
    // =========================================================================================================

    private void StartFlinch(Entity target, in CharacterHitEvent hit, in HitReactionComponent reaction)
    {
        if (reaction.FlinchStrength <= 0f || hit.Impulse <= 0f) return;

        var lookup = new Dictionary<string, Entity>(StringComparer.Ordinal);
        SkeletonHierarchy.BuildBoneNameMap(target, lookup);
        if (!lookup.TryGetValue(hit.Bone, out var bone)) return;

        if (!_flinches.TryGetValue(target, out var flinch))
            _flinches[target] = flinch = new Flinch();
        flinch.MaxRadians = reaction.MaxFlinchDegrees * MathF.PI / 180f;

        Vector3 dir = SafeNormalize(hit.Direction);
        float falloff = 1f;
        Entity current = bone;
        for (int depth = 0; depth < 3 && SkeletonHierarchy.IsAlive(current) && current.Has<BoneComponent>(); depth++)
        {
            var world = SkeletonHierarchy.ComputeWorldMatrix(current);
            var boneRot = BoneColliderMath.ExtractRotation(world);
            Vector3 lever = PerpendicularLever((hit.Point - world.GetTranslation()).ToFloat(), dir, boneRot);
            // Torque direction (world) from the impulse acting at the hit point.
            Vector3 axis = Vector3.Cross(lever, dir);
            Vector3 angularVelocityWorld = axis * (hit.Impulse * FlinchGain * reaction.FlinchStrength * falloff);
            Vector3 local = Vector3.Transform(angularVelocityWorld, Quaternion.Inverse(BoneColliderMath.ExtractRotation(world)));

            string name = current.Get<BoneComponent>().BoneName ?? string.Empty;
            flinch.Bones.TryGetValue(name, out var state);
            state.Push += local; // fed in over FlinchRampTime by StepFlinches
            flinch.Bones[name] = state;

            falloff *= 0.5f;
            if (!SkeletonHierarchy.TryGetParent(current, out current)) break;
        }
    }

    private void StepFlinches(float dt)
    {
        if (_flinches.Count == 0) return;
        float omega = MathF.Tau * FlinchFrequency;
        float k = omega * omega, c = 2f * FlinchDamping * omega;

        _scratch.Clear();
        foreach (var (rig, flinch) in _flinches)
        {
            if (!SkeletonHierarchy.IsAlive(rig)) { _scratch.Add(rig); continue; }

            bool active = false;
            foreach (var name in flinch.Bones.Keys.ToList())
            {
                var st = flinch.Bones[name];
                // Semi-implicit Euler, substepped so stiff springs stay stable at low frame rates. The pending push is an
                // angular acceleration over the ramp, not a velocity step.
                int steps = Math.Max(1, (int)MathF.Ceiling(dt / 0.008f));
                float h = dt / steps;
                float ramp = MathF.Max(0.005f, FlinchRampTime);
                for (int i = 0; i < steps; i++)
                {
                    Vector3 feed = st.Push * MathF.Min(1f, h / ramp);
                    st.Push -= feed;
                    st.Velocity += feed + (-k * st.Angle - c * st.Velocity) * h;
                    st.Angle += st.Velocity * h;
                }
                if (st.Push.LengthSquared() < 1e-8f) st.Push = Vector3.Zero;
                // Guard only against runaway values; the visible limit is the soft one applied when posing.
                float len = st.Angle.Length(), hard = flinch.MaxRadians * 3f;
                if (len > hard) { st.Angle *= hard / len; st.Velocity *= 0.5f; }
                flinch.Bones[name] = st;
                float shown = SoftLimit(st.Angle, flinch.MaxRadians).Length();
                if (_flinchPeaks.Count < 4096 || _flinchPeaks.ContainsKey((rig, name)))
                    _flinchPeaks[(rig, name)] = MathF.Max(_flinchPeaks.GetValueOrDefault((rig, name)), shown);
                if (st.Angle.LengthSquared() > 1e-6f || st.Velocity.LengthSquared() > 1e-4f || st.Push.LengthSquared() > 1e-6f) active = true;
            }
            if (!active) _scratch.Add(rig);
        }
        foreach (var rig in _scratch) _flinches.Remove(rig);
    }

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.Overlay || !_flinches.TryGetValue(ev.RootEntity, out var flinch)) return;

        foreach (var (bone, state) in flinch.Bones)
        {
            if (!ev.WorkingBones.TryGetValue(bone, out var sample)) continue;
            Vector3 shown = SoftLimit(state.Angle, flinch.MaxRadians);
            float angle = shown.Length();
            if (angle < 1e-5f) continue;
            var perturb = Quaternion.CreateFromAxisAngle(shown / angle, angle);
            // Rotate in the bone's own frame, after its animated local rotation.
            sample.Rotation = Quaternion.Normalize(Quaternion.Concatenate(perturb, sample.Rotation));
            ev.WorkingBones[bone] = sample;
        }
    }

    /// <summary>Current flinch rotation of a bone in radians (tests / debug).</summary>
    public float FlinchAngle(Entity rig, string bone) =>
        _flinches.TryGetValue(rig, out var f) && f.Bones.TryGetValue(bone, out var s) ? SoftLimit(s.Angle, f.MaxRadians).Length() : 0f;

    /// <summary>
    /// Unit lever arm perpendicular to <paramref name="dir"/>. A hit at the pivot, or one pushing straight along the bone,
    /// has no usable lever; fall back to the bone's own axes so the hit still rocks the bone instead of doing nothing.
    /// </summary>
    private static Vector3 PerpendicularLever(Vector3 lever, Vector3 dir, Quaternion boneRot)
    {
        Span<Vector3> candidates = stackalloc Vector3[]
        {
            lever,
            Vector3.Transform(Vector3.UnitY, boneRot),
            Vector3.Transform(Vector3.UnitX, boneRot),
            Vector3.Transform(Vector3.UnitZ, boneRot),
        };
        foreach (var c in candidates)
        {
            Vector3 perp = c - Vector3.Dot(c, dir) * dir;
            if (c.LengthSquared() > 1e-4f && perp.LengthSquared() > 0.01f * c.LengthSquared()) return Vector3.Normalize(perp);
        }
        return Vector3.UnitY;
    }

    /// <summary>Largest flinch rotation (radians) a bone has reached since the last <see cref="ClearFlinchPeaks"/> (tests / debug).</summary>
    public float FlinchPeak(Entity rig, string bone) => _flinchPeaks.GetValueOrDefault((rig, bone));

    public void ClearFlinchPeaks() => _flinchPeaks.Clear();

    private static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() > 1e-10f ? Vector3.Normalize(v) : Vector3.UnitZ;
}
