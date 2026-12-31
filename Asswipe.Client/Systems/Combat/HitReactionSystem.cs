using Asswipe.Shared.Events.Body;
using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Furniture;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Furniture;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Physics;
using Asswipe.Systems.Physics;
using Asswipe.Shared.Components.IK;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Turns <see cref="CharacterHitEvent"/>s into the cheapest reaction that sells them (Overgrowth-style selective physics),
/// with one rule set for the player and every enemy (<see cref="HitReactionRules"/>):
/// <list type="number">
/// <item><b>Flinch</b> (normal hits): a damped spring rotation on the hit bone and two parents, added in the OverlayAdditive stage of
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
/// Runs at Main / -55 (before AnimationEvaluationSystem, whose OverlayAdditive stage applies the flinch springs).
/// </summary>
public sealed class HitReactionSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private StumbleSystem _stumble = default!;
    [Dependency] private GetUpSystem _getUp = default!;
    [Dependency] private ChairBuckleSystem _buckle = default!;
    [Dependency] private FlinchSystem _flinch = default!;
    [Dependency] private FallPoseSystem _fall = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -55;

    /// <summary>Cap on dynamic ragdoll bodies in the world. Bodies that lie asleep don't count.</summary>
    public int MaxDynamicBodies { get; set; } = 90;
    /// <summary>Whole-body knockdowns at once (limp corpses not counted).</summary>
    public int MaxKnockdowns { get; set; } = 4;
    /// <summary>Partial chain reactions at once.</summary>
    public int MaxPartials { get; set; } = 8;
    /// <summary>How long a partial reaction is simulated (s) before handing back to animation.</summary>
    public float PartialSeconds { get; set; } = 0.55f;

    /// <summary>Share of the limb spin (RagdollSystem.QueueLimbImpact) a hit on a body already down gives.</summary>
    public float DownLimbImpactShare { get; set; } = 0.5f;

    /// <summary>Last decisions (tests, console, profiler).</summary>
    public readonly List<(Entity Target, HitReactionDecision Decision, HitReactionTier Applied)> RecentDecisions = new();

    private readonly List<Entity> _scratch = new();
    private readonly QueryDescription _reactQuery = new QueryDescription().WithAll<HitReactionComponent>();


    // =========================================================================================================
    // Entry points
    // =========================================================================================================

    /// <summary>A killed or dying body can't act (some deaths only mark the reaction, with no DeadComponent).</summary>
    [Event]
    public void OnCanAct(Entity<HitReactionComponent> ent, ref CanActEvent ev)
    {
        if (ev.Cancelled) return;
        ref readonly var r = ref ent.Comp;
        ev.Cancelled = r.Dead || r.Dying;
    }

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev) => React(ev);

    /// <summary>Decides and starts the reaction to one hit. Returns the tier actually applied.</summary>
    public HitReactionTier React(in CharacterHitEvent hit)
    {
        Entity target = hit.Target;
        if (!SkeletonHierarchy.IsAlive(target)) return HitReactionTier.None;

        // All structural changes before any component ref is taken (adding a component moves the entity's storage).
        if (!target.Has<HitReactionComponent>()) AddComponent(target, new HitReactionComponent());
        if (!target.Has<AnimatedRigComponent>() && !target.Has<AnimationComponent>() && !target.Has<ProceduralLocomotionComponent>())
            AddComponent(target, new AnimatedRigComponent()); // the flinch OverlayAdditive stage needs the rig to be evaluated
        if (target.Has<RagdollComponent>() && !target.Has<AnimationFightComponent>())
            AddComponent(target, new AnimationFightComponent()); // ragdoll recovery snapshots blend through it

        ref var reaction = ref target.Get<HitReactionComponent>();
        var decision = HitReactionRules.Classify(reaction, hit.Impulse, hit.Flags);

        HitReactionTier tier = ApplyBudget(target, decision);
        Vector3 impulse = SafeNormalize(hit.Direction) * hit.Impulse;
        bool hasRagdoll = target.Has<RagdollComponent>();
        if (!hasRagdoll && tier >= HitReactionTier.Knockdown) tier = HitReactionTier.Flinch;

        var mode = hasRagdoll ? target.Get<RagdollComponent>().Mode : RagdollMode.Animated;
        if (reaction.Dying)
        {
            // Still on its feet after a lethal hit: the next one drops it.
            Die(target, hit, impulse);
            Record(target, decision, HitReactionTier.Limp);
            return HitReactionTier.Limp;
        }
        if (tier == HitReactionTier.Limp && !reaction.Dead && hasRagdoll && mode == RagdollMode.Animated && reaction.DeathDelay > 0f
            && decision.EffectiveImpulse < reaction.KnockdownThreshold * MathF.Max(0.05f, reaction.Stability))
        {
            // Delayed ragdoll: it takes the hit, clutches it and stays up a moment before it falls.
            reaction.Dying = true;
            reaction.DyingLeft = reaction.DeathDelay * (0.6f + 0.8f * Random.Shared.NextSingle());
            _flinch.Start(target, hit, reaction);
            Record(target, decision, HitReactionTier.Flinch);
            return HitReactionTier.Flinch;
        }
        if (mode is RagdollMode.Active or RagdollMode.Limp && tier != HitReactionTier.Limp)
        {
            // Hit again while it stumbles: another push to step after, and longer to find its feet.
            var scfg = StumbleSystem.Config(target);
            if (reaction.Stumbling && scfg.HitStumble)
            {
                float severity = decision.EffectiveImpulse / MathF.Max(1f, reaction.KnockdownThreshold);
                Vector3 dir = Upright.Level(hit.Direction, CombatMovementSystem.UpOf(target));
                if (dir.LengthSquared() > 1e-6f)
                {
                    Vector3 push = Vector3.Normalize(dir) * _stumble.KnockbackSpeed(target, hit.Impulse);
                    foreach (var b in StumbleSystem.StumbleBodies) _ragdolls.AddBodyVelocity(target, b, push, Vector3.Zero);
                    reaction.StumbleDirection = Vector3.Normalize(dir);
                }
                reaction.StumbleSeverity = MathF.Max(reaction.StumbleSeverity, severity);
                _ragdolls.QueueImpulse(target, hit.Bone, impulse * _stumble.LimbShare(target, hit.Bone), hit.Point);
                Record(target, decision, HitReactionTier.Knockdown);
                return HitReactionTier.Knockdown;
            }
            // Already on the floor / flying: just push the body that was hit.
            _ragdolls.QueueImpulse(target, hit.Bone, impulse, hit.Point);
            _ragdolls.QueueLimbImpact(target, impulse * DownLimbImpactShare);
            if (reaction.KnockedDown) reaction.StillTime = 0f;
            Record(target, decision, mode == RagdollMode.Limp ? HitReactionTier.Limp : HitReactionTier.Knockdown);
            return mode == RagdollMode.Limp ? HitReactionTier.Limp : HitReactionTier.Knockdown;
        }

        // Every blow to the body below the launch line goes to the ragdoll stumble: the legs step after the push
        // (SIMBICON) instead of the animated lean. How hard it was sets the push and how long the stumble may last.
        float hitSeverity = decision.EffectiveImpulse / MathF.Max(1f, reaction.KnockdownThreshold);
        var stumbleCfg = StumbleSystem.Config(target);
        if (tier is HitReactionTier.Flinch or HitReactionTier.Knockdown && stumbleCfg.HitStumble
            && (!StumbleSystem.IsHead(hit.Bone) || hitSeverity >= stumbleCfg.HeadStumbleSeverity)
            && !reaction.KnockedDown && decision.EffectiveImpulse >= stumbleCfg.StumbleMinImpulse && StumbleBudget(target)
            && (StumbleSystem.IsHead(hit.Bone) || tier == HitReactionTier.Knockdown || _stumble.NeedsStep(target, hit.Impulse))
            && _stumble.CanStumble(target, hit, decision, out float hitStrength, out float hitHips))
        {
            float severity = hitSeverity;
            float fallMuscle = MathF.Min(decision.Muscle, MathF.Max(reaction.KnockdownMuscle, 0.15f));
            KnockDown(target, fallMuscle);
            _stumble.StartStumble(target, decision with { Muscle = fallMuscle }, hitStrength, hitHips);
            ref var rs = ref target.Get<HitReactionComponent>();
            rs.StumbleSeverity = severity;
            _stumble.PushStumble(target, hit, severity);
            _ragdolls.QueueImpulse(target, hit.Bone, impulse * _stumble.LimbShare(target, hit.Bone), hit.Point);
            HitStumbles++;
            Record(target, decision, HitReactionTier.Knockdown);
            return HitReactionTier.Knockdown;
        }

        // Ordinary hits transfer momentum even when the fighter stays on their feet.
        // Ragdolls and parry contacts have their own impulse paths.
        if (tier is HitReactionTier.None or HitReactionTier.Flinch && hit.Impulse > 0f
            && (hit.Flags & (HitFlags.Contact | HitFlags.FlinchOnly)) == 0 && target.Has<CombatMovementComponent>())
            target.Get<CombatMovementComponent>().PendingHitVelocity += SafeNormalize(hit.Direction) * _stumble.KnockbackSpeed(target, hit.Impulse);

        switch (tier)
        {
            case HitReactionTier.Flinch:
                _flinch.Start(target, hit, reaction);
                break;

            case HitReactionTier.Knockdown:
                // Euphoria-style: a conscious body on its feet fights to stay up before it falls. With the stumble on, the
                // ragdoll takes the blow and its legs step to catch it (RagdollSystem's balance: ankles, hips, SIMBICON steps);
                // otherwise the animated stagger (BalanceSystem) slides the feet after the centre of mass.
                if (_stumble.CanStumble(target, hit, decision, out float stumbleStrength, out float stumbleHips))
                {
                    KnockDown(target, decision.Muscle);
                    _stumble.StartStumble(target, decision, stumbleStrength, stumbleHips);
                    _stumble.PushStumble(target, hit, decision.EffectiveImpulse / MathF.Max(1f, reaction.KnockdownThreshold));
                    _ragdolls.QueueImpulse(target, hit.Bone, impulse * stumbleCfg.HardHitLimbShare, hit.Point);
                    if (stumbleCfg.StumbleLimbImpactShare > 0f) _ragdolls.QueueLimbImpact(target, impulse * stumbleCfg.StumbleLimbImpactShare);
                    break;
                }
                // From a partial reaction straight into the full ragdoll: the bodies already simulated keep their state (the
                // old exit with no recovery snapped the hit limb back to the animation for one frame first).
                KnockDown(target, decision.Muscle);
                _ragdolls.QueueImpulse(target, hit.Bone, impulse, hit.Point);
                _ragdolls.QueueLimbImpact(target, impulse);
                break;

            case HitReactionTier.Limp:
                Die(target, hit, impulse);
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
        bool fromAnimation = target.Get<RagdollComponent>().Mode is RagdollMode.Animated or RagdollMode.Partial;
        _ragdolls.EnterActive(target);
        // Keep the body's momentum: the new bodies start with the character's velocity instead of at rest.
        if (fromAnimation && target.Has<CombatMovementComponent>())
            _ragdolls.QueueVelocity(target, target.Get<CombatMovementComponent>().Velocity);
        ref var ragdoll = ref target.Get<RagdollComponent>();
        ragdoll.Muscle = muscle;
        ragdoll.Balance = 0f; // falls, braces with its limbs, then gets up
        ragdoll.PoseMatch = 0f;
        reaction.KnockedDown = true;
        // A flinch spring still running would keep jerking the pose the ragdoll's motors now track.
        _flinch.Clear(target);
        reaction.Stumbling = false; reaction.StumbleTime = 0f; reaction.RecoverTime = 0f;
        reaction.RightingTime = 0f; reaction.Righting = 0f; reaction.RightingRoll = false;
        reaction.Struggling = false; reaction.StruggleRest = 0f;
        reaction.Falling = false; reaction.Tripped = false; reaction.Catch = 0f; reaction.TripTime = 0f;
        reaction.StillTime = 0f;
        reaction.DownTime = 0f;
        return true;
    }

    /// <summary>
    /// An upright body that goes out cold does not drop limp: it goes straight into balancing (the ragdoll stumble with no
    /// push), on whatever muscle it has left, and falls when that runs out (StumbleSystem.StepStumble never calls an
    /// unconscious body caught). Returns false when it cannot (no ragdoll, already down, in the air).
    /// </summary>
    public bool BeginBalancing(Entity target)
    {
        if (!SkeletonHierarchy.IsAlive(target) || !target.Has<RagdollComponent>()) return false;
        if (target.Has<HitReactionComponent>())
        {
            var rc = target.Get<HitReactionComponent>();
            if (rc.KnockedDown || rc.Stumbling || rc.Dead || rc.Dying) return false;
        }
        if (target.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return false;
        if (target.Has<SeatedComponent>()) return KnockDown(target, StumbleSystem.Config(target).StumbleMuscle); // it slumps where it sits
        var bones = SkeletonHierarchy.BoneMap(target);
        if (!bones.TryGetValue("hips", out var hipsBone)) return false;
        var hips = SkeletonHierarchy.ComputeWorldMatrix(hipsBone).GetTranslation();
        float height = _stumble.HeightOverFloor(target, hips, out bool found);
        if (!found) return false;
        float muscle = StumbleSystem.Config(target).StumbleMuscle;
        if (!KnockDown(target, muscle)) return false;
        _stumble.StartStumble(target, new HitReactionDecision(HitReactionTier.Knockdown, 0f, 0, muscle), 1f, height);
        return true;
    }

    // =========================================================================================================
    // The stumble: an active ragdoll fighting to stay on its feet before it gives up and falls
    // =========================================================================================================

    /// <summary>Blows that sent the body stumbling on its legs (tests, debug).</summary>
    public int HitStumbles { get; private set; }

    private bool StumbleBudget(Entity target)
    {
        if (!target.Has<RagdollComponent>()) return false;
        if (_ragdolls.TotalDynamicBodies + _ragdolls.BodiesFor(target) > MaxDynamicBodies) return false;
        return target.Has<PlayerComponent>() || _ragdolls.CountInMode(RagdollMode.Active) < MaxKnockdowns;
    }

    /// <summary>Goes limp now (pushed by <paramref name="impulse"/> at the hit, if any).</summary>
    private void Die(Entity target, in CharacterHitEvent hit, Vector3 impulse)
    {
        ref var reaction = ref target.Get<HitReactionComponent>();
        reaction.KnockoutLimp = false;
        reaction.Dead = true;
        reaction.Dying = false;
        reaction.KnockedDown = false;
        if (!target.Has<RagdollComponent>()) return;
        _ragdolls.EnterLimp(target);
        if (target.Has<CombatMovementComponent>()) _ragdolls.QueueVelocity(target, target.Get<CombatMovementComponent>().Velocity);
        if (impulse.LengthSquared() > 0f)
        {
            _ragdolls.QueueImpulse(target, hit.Bone, impulse, hit.Point);
            _ragdolls.QueueLimbImpact(target, impulse);
        }
    }

    /// <summary>Dying on its feet: the knees give a little more each moment, then it falls.</summary>
    private void UpdateDying(Entity entity, ref HitReactionComponent reaction, float dt)
    {
        reaction.DyingLeft -= dt;
        if (entity.Has<CombatMovementComponent>())
        {
            ref var move = ref entity.Get<CombatMovementComponent>();
            move.Crouch = MathF.Min(0.8f, move.Crouch + dt * 0.6f);
        }
        if (reaction.DyingLeft > 0f) return;
        Die(entity, new CharacterHitEvent(entity, "chest", default, Vector3.Zero, 0f, 0f, HitFlags.Lethal), Vector3.Zero);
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
                _ => 0
            };
            bool overBodies = needed > 0 && _ragdolls.TotalDynamicBodies + needed > MaxDynamicBodies;
            bool overCount = !player && (
                (tier == HitReactionTier.Knockdown && _ragdolls.CountInMode(RagdollMode.Active) >= MaxKnockdowns));
            if (!overBodies && !overCount) break;
            tier = HitReactionRules.Downgrade(tier);
        }
        return tier;
    }

    // =========================================================================================================
    // Per frame: knockdown recovery, stagger decay
    // =========================================================================================================

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;

        _scratch.Clear();
        Core.World.Query(in _reactQuery, (Entity e) => _scratch.Add(e));
        foreach (var entity in _scratch)
        {
            ref var reaction = ref entity.Get<HitReactionComponent>();
            if (reaction.Dying) { UpdateDying(entity, ref reaction, deltaTime); continue; }
            if (!reaction.KnockedDown)
            {
                if (reaction.RecoveryPhase == FallRecoveryPhase.Rising && entity.Has<CombatMovementComponent>() && entity.Get<CombatMovementComponent>().GettingUp)
                    continue;
                reaction.AirborneHold = false;
                reaction.RecoveryPhase = FallRecoveryPhase.Standing;
                continue;
            }
            // Creatures without nerves can still be knocked out by impact daze.
            if (!entity.Has<NerveComponent>() && entity.Has<KnockoutComponent>())
                SetKnockoutLimp(entity, entity.Get<KnockoutComponent>().State == KnockoutState.Out,
                    entity.Get<KnockoutComponent>().OutMuscle);
            UpdateKnockdown(entity, ref reaction, deltaTime);
        }

    }

    // Keep the saved pre-knockdown settings. Only a temporary knockout may resume active recovery.
    public void SetKnockoutLimp(Entity rig, bool unconscious, float wakingMuscle)
    {
        if (!rig.Has<HitReactionComponent>() || !rig.Has<RagdollComponent>()) return;
        ref var reaction = ref rig.Get<HitReactionComponent>();
        if (reaction.Dead || reaction.Dying || !reaction.KnockedDown) return;
        if (unconscious && !reaction.KnockoutLimp && rig.Get<RagdollComponent>().Mode == RagdollMode.Active)
            reaction.KnockoutLimp = _ragdolls.EnterLimp(rig);
        else if (!unconscious && reaction.KnockoutLimp)
        {
            reaction.KnockoutLimp = false;
            _ragdolls.EnterActive(rig, reaction.SelfRagdoll ? 0f : wakingMuscle);
            reaction.DownTime = reaction.StillTime = 0f;
        }
    }

    private void UpdateKnockdown(Entity entity, ref HitReactionComponent reaction, float dt)
    {
        if (reaction.KnockoutLimp && entity.Has<RagdollComponent>() &&
            entity.Get<RagdollComponent>().Mode == RagdollMode.Limp) return;
        if (!entity.Has<RagdollComponent>() || entity.Get<RagdollComponent>().Mode != RagdollMode.Active)
        {
            reaction.KnockedDown = false;
            reaction.AirborneHold = false;
            reaction.RecoveryPhase = FallRecoveryPhase.Standing;
            return;
        }

        reaction.DownTime += dt;
        ref var ragdoll = ref entity.Get<RagdollComponent>();
        _fall.Step(entity, ref reaction, ref ragdoll, dt);
        if (reaction.Stumbling)
        {
            reaction.RecoveryPhase = FallRecoveryPhase.Stumbling;
            // Still fighting to stay up: no getting-up logic until it has either caught itself or gone down.
            if (_stumble.StepStumble(entity, ref reaction, ref ragdoll, dt)) return;
            if (!entity.Has<HitReactionComponent>() || !entity.Get<HitReactionComponent>().KnockedDown) return;
            reaction.DownTime = 0f;
            reaction.RecoveryPhase = FallRecoveryPhase.GroundedDown;
        }

        // Gone limp on purpose (the ragdoll key): stays limp and down until the key is pressed again.
        if (reaction.SelfRagdoll)
        {
            ragdoll.Muscle = 0f;
            reaction.DownTime = 0f;
            reaction.StillTime = 0f;
            if (entity.Has<CombatMovementComponent>()) entity.Get<CombatMovementComponent>().GetUpRequested = false;
            return;
        }

        if (Chairs.Buckled(entity)) _buckle.StepDown(entity, ref reaction, ref ragdoll, dt);
        else _getUp.StepDown(entity, ref reaction, ref ragdoll, dt);
    }

    /// <summary>
    /// The ragdoll key: goes limp on the spot (an active ragdoll with no muscle that stays down), and a second press gets
    /// up again (<see cref="GetUpSystem.GetUpFromLimp"/>).
    /// </summary>
    public void ToggleRagdoll(Entity entity)
    {
        if (!SkeletonHierarchy.IsAlive(entity) || !entity.Has<RagdollComponent>()) return;
        if (entity.Has<HitReactionComponent>() && entity.Get<HitReactionComponent>().KnockedDown)
        {
            ref var r = ref entity.Get<HitReactionComponent>();
            if (r.Dead) return;
            if (!r.SelfRagdoll) return; // knocked down by something else: the usual get-up rules apply
            if (Chairs.Buckled(entity)) _buckle.SitUpFromLimp(entity, ref r);
            else _getUp.GetUpFromLimp(entity, ref r);
            return;
        }
        if (!KnockDown(entity, 0f)) return;
        entity.Get<HitReactionComponent>().SelfRagdoll = true;
    }

    /// <summary>Revives a limp character (respawn, editor reset).</summary>
    public void Revive(Entity entity)
    {
        if (!entity.Has<HitReactionComponent>()) return;
        ref var reaction = ref entity.Get<HitReactionComponent>();
        reaction.KnockoutLimp = false;
        reaction.Dead = false;
        reaction.Dying = false;
        reaction.KnockedDown = false;
        reaction.SelfRagdoll = false;
        reaction.Struggling = false;
        reaction.StruggleRest = 0f;
        reaction.RightingTime = 0f;
        reaction.Righting = 0f;
        _ragdolls.ExitRagdoll(entity, 0.4f);
    }

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        // Self-righting & fall bracing: procedural whole-body righting is evaluated by ProceduralAnimationSystem.Righting.
        if (ev.Stage == PoseEvaluationStage.OverlayAdditive && ev.RootEntity.Has<HitReactionComponent>())
        {
            var r = ev.RootEntity.Get<HitReactionComponent>();
            if (r.KnockedDown) _fall.Pose(ev, r);
        }
    }

    private static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() > 1e-10f ? Vector3.Normalize(v) : Vector3.UnitZ;
}
