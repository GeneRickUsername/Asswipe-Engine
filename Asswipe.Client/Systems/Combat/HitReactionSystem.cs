using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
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
using Asswipe.Client.Systems.Animation;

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

    /// <summary>Share of the limb spin (RagdollSystem.QueueLimbImpact) a hit on a body already down gives.</summary>
    public float DownLimbImpactShare { get; set; } = 0.5f;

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
            StartFlinch(target, hit, reaction);
            Record(target, decision, HitReactionTier.Flinch);
            return HitReactionTier.Flinch;
        }
        if (mode is RagdollMode.Active or RagdollMode.Limp && tier != HitReactionTier.Limp)
        {
            // Hit again while it stumbles: another push to step after, and longer to find its feet.
            if (reaction.Stumbling && HitStumble)
            {
                float severity = decision.EffectiveImpulse / MathF.Max(1f, reaction.KnockdownThreshold);
                Vector3 dir = hit.Direction; dir.Y = 0f;
                if (dir.LengthSquared() > 1e-6f)
                {
                    Vector3 push = Vector3.Normalize(dir) * Math.Clamp(severity * StumblePushAtKnockdown, StumbleMinPush, StumbleMaxPush);
                    foreach (var b in StumbleBodies) _ragdolls.AddBodyVelocity(target, b, push, Vector3.Zero);
                    reaction.StumbleDirection = Vector3.Normalize(dir);
                }
                float duration = reaction.StumbleDuration > 0f ? reaction.StumbleDuration : StumbleSeconds;
                reaction.StumbleDuration = MathF.Min(StumbleSeconds, MathF.Max(duration, reaction.StumbleTime + StumbleBaseSeconds + StumbleSecondsPerSeverity * severity));
                reaction.StumbleSeverity = MathF.Max(reaction.StumbleSeverity, severity);
                _ragdolls.QueueImpulse(target, hit.Bone, impulse * LimbShare(hit.Bone), hit.Point);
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
        if (tier is HitReactionTier.Flinch or HitReactionTier.Partial or HitReactionTier.Knockdown && HitStumble
            && (!IsHead(hit.Bone) || hitSeverity >= HeadStumbleSeverity)
            && !reaction.KnockedDown && decision.EffectiveImpulse >= StumbleMinImpulse && StumbleBudget(target)
            && CanStumble(target, hit, decision, out float hitStrength, out float hitHips))
        {
            float severity = hitSeverity;
            // A knockdown-level blow to the head: it steps back to catch itself first, and once on its feet the head rings
            // (KnockoutSystem waits for the stumble to end, then the woozy stretch and the collapse).
            if (tier == HitReactionTier.Knockdown && RingHeads && IsHead(hit.Bone)
                && (hit.Flags & (HitFlags.Knockdown | HitFlags.Launch | HitFlags.Lethal)) == 0
                && decision.EffectiveImpulse < reaction.LaunchThreshold && target.Has<CombatMovementComponent>())
            {
                reaction.HeadRung = true;
                HeadsRung++;
            }
            float fallMuscle = MathF.Min(decision.Muscle, MathF.Max(reaction.KnockdownMuscle, 0.15f));
            KnockDown(target, fallMuscle);
            StartStumble(target, decision with { Muscle = fallMuscle }, hitStrength, hitHips);
            ref var rs = ref target.Get<HitReactionComponent>();
            rs.StumbleDuration = Math.Clamp(StumbleBaseSeconds + StumbleSecondsPerSeverity * severity, StumbleBaseSeconds, StumbleSeconds);
            rs.StumbleSeverity = severity;
            PushStumble(target, hit, severity);
            _ragdolls.QueueImpulse(target, hit.Bone, impulse * LimbShare(hit.Bone), hit.Point);
            HitStumbles++;
            Record(target, decision, HitReactionTier.Knockdown);
            return HitReactionTier.Knockdown;
        }

        // A knockdown-level blow to the head doesn't drop the body at once: the head rings (KnockoutSystem's woozy stretch:
        // the body stumbles about for a few seconds losing its legs, then goes out cold). Only a launch-level one drops it.
        if (tier == HitReactionTier.Knockdown && RingHeads && IsHead(hit.Bone) && !reaction.KnockedDown
            && (hit.Flags & (HitFlags.Knockdown | HitFlags.Launch | HitFlags.Lethal)) == 0
            && decision.EffectiveImpulse < reaction.LaunchThreshold && target.Has<CombatMovementComponent>())
        {
            reaction.HeadRung = true;
            HeadsRung++;
            tier = HitReactionTier.Flinch;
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
                // Euphoria-style: a conscious body on its feet fights to stay up before it falls. With the stumble on, the
                // ragdoll takes the blow and its legs step to catch it (RagdollSystem's balance: ankles, hips, SIMBICON steps);
                // otherwise the animated stagger (BalanceSystem) slides the feet after the centre of mass.
                if (CanStumble(target, hit, decision, out float stumbleStrength, out float stumbleHips))
                {
                    KnockDown(target, decision.Muscle);
                    StartStumble(target, decision, stumbleStrength, stumbleHips);
                    PushStumble(target, hit, decision.EffectiveImpulse / MathF.Max(1f, reaction.KnockdownThreshold));
                    _ragdolls.QueueImpulse(target, hit.Bone, impulse * HardHitLimbShare, hit.Point);
                    if (StumbleLimbImpactShare > 0f) _ragdolls.QueueLimbImpact(target, impulse * StumbleLimbImpactShare);
                    break;
                }
                if (TryStartStagger(target, hit, decision, impulse)) { tier = HitReactionTier.Flinch; StartFlinch(target, hit, reaction); break; }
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
        _flinches.Remove(target);
        reaction.Stumbling = false; reaction.StumbleTime = 0f;
        reaction.Staggering = false; reaction.StaggerLeft = 0f; reaction.StaggerPush = Vector3.Zero;
        reaction.RightingTime = 0f; reaction.Righting = 0f; reaction.RightingRoll = false;
        reaction.Struggling = false; reaction.StruggleRest = 0f;
        reaction.Falling = false; reaction.Tripped = false; reaction.Catch = 0f; reaction.TripTime = 0f;
        reaction.StillTime = 0f;
        reaction.DownTime = 0f;
        reaction.Poise = 0f;
        return true;
    }

    // =========================================================================================================
    // The stumble: an active ragdoll fighting to stay on its feet before it gives up and falls
    // =========================================================================================================

    /// <summary>
    /// Every blow to the body steps it: one at <see cref="StumbleMinImpulse"/> N·s of effective impulse or more, below the
    /// launch line, sends the body into the ragdoll stumble (SIMBICON steps) instead of the animated lean. Its severity is
    /// the effective impulse over the knockdown threshold (1 = a knockdown-level blow). It sets:
    /// <list type="bullet">
    /// <item>the push the whole body gets the way the blow went: <see cref="StumblePushAtKnockdown"/> m/s per unit of severity,
    /// between <see cref="StumbleMinPush"/> and <see cref="StumbleMaxPush"/> (a tap rocks it on its ankles; the balance tests
    /// took 1-2 steps at 1.3 m/s and about 5 at 2 m/s);</item>
    /// <item>how long it may stumble before it must have caught itself: <see cref="StumbleBaseSeconds"/> plus
    /// <see cref="StumbleSecondsPerSeverity"/> per unit, at most <see cref="StumbleSeconds"/>.</item>
    /// </list>
    /// The struck bone gets <see cref="HardHitLimbShare"/> of the blow on top (a full share spun the trunk off its legs).
    /// Over the ragdoll budget (<see cref="MaxDynamicBodies"/>, <see cref="MaxKnockdowns"/> for enemies) a blow falls back to
    /// the old reactions.
    /// </summary>
    public bool HitStumble { get; set; } = true;
    public float StumbleMinImpulse { get; set; } = 2f;
    public float StumblePushAtKnockdown { get; set; } = 1.9f;
    public float StumbleMinPush { get; set; } = 0.15f;
    public float StumbleMaxPush { get; set; } = 2.6f;
    public float StumbleBaseSeconds { get; set; } = 0.8f;
    public float StumbleSecondsPerSeverity { get; set; } = 1.7f;
    public float HardHitLimbShare { get; set; } = 0.35f;
    /// <summary>The share for a blow to a leg: the body is pushed and steps back; a full spin swept the struck leg out
    /// behind it into the splits.</summary>
    public float LegHitLimbShare { get; set; } = 0.12f;
    /// <summary>Head blows at least this share of a knockdown step the body back to catch itself (lighter ones only snap
    /// the head and neck).</summary>
    public float HeadStumbleSeverity { get; set; } = 0.3f;
    /// <summary>The share for a blow to the head: a light head on a full share snapped the trunk back past saving.</summary>
    public float HeadHitLimbShare { get; set; } = 0.1f;
    /// <summary>Share of the body push a head blow gives.</summary>
    public float HeadPushShare { get; set; } = 0.75f;

    private float LimbShare(string bone) => IsLeg(bone) ? LegHitLimbShare : IsHead(bone) ? HeadHitLimbShare : HardHitLimbShare;

    private static bool IsLeg(string bone) =>
        bone.StartsWith("thigh", StringComparison.Ordinal) || bone.StartsWith("shin", StringComparison.Ordinal) || bone.StartsWith("foot", StringComparison.Ordinal) || bone.StartsWith("toe", StringComparison.Ordinal);
    /// <summary>Blows that sent the body stumbling on its legs (tests, debug).</summary>
    public int HitStumbles { get; private set; }

    private bool StumbleBudget(Entity target)
    {
        if (!target.Has<RagdollComponent>()) return false;
        if (_ragdolls.TotalDynamicBodies + _ragdolls.BodiesFor(target) > MaxDynamicBodies) return false;
        return target.Has<PlayerComponent>() || _ragdolls.CountInMode(RagdollMode.Active) < MaxKnockdowns;
    }

    private void PushStumble(Entity target, in CharacterHitEvent hit, float severity)
    {
        Vector3 dir = hit.Direction; dir.Y = 0f;
        if (dir.LengthSquared() < 1e-6f) return;
        dir = Vector3.Normalize(dir);
        float speed = Math.Clamp(severity * StumblePushAtKnockdown, StumbleMinPush, StumbleMaxPush);
        // The head is light: a blow there snaps it back and rocks the body, it doesn't carry the whole body as far.
        if (IsHead(hit.Bone)) speed *= HeadPushShare;
        Vector3 carried = target.Has<CombatMovementComponent>() ? target.Get<CombatMovementComponent>().Velocity : Vector3.Zero;
        _ragdolls.QueueVelocity(target, carried + dir * speed);
        if (target.Has<HitReactionComponent>()) target.Get<HitReactionComponent>().StumbleDirection = dir;
    }

    /// <summary>Knockdown-level head blows ring the head (a woozy stumble, then out cold) instead of dropping the body.</summary>
    public bool RingHeads { get; set; } = true;
    /// <summary>Head blows rung so far (tests, debug).</summary>
    public int HeadsRung { get; private set; }

    private static bool IsHead(string bone) => bone is "head" or "neck" || bone.StartsWith("jaw", StringComparison.Ordinal);

    /// <summary>Muscle a downed body relaxes to while it lies there and nothing else asks for more.</summary>
    public float DownRestingMuscle { get; set; } = 0.22f;

    // =========================================================================================================
    // The stagger: on its feet, stepping after the push (BalanceSystem), until it rights itself or falls
    // =========================================================================================================

    /// <summary>
    /// A blow hard enough to floor a conscious body first staggers it on its feet (animated, the balance's recovery steps
    /// chasing the centre of mass, arms out) for up to <see cref="StaggerSeconds"/>. It rights itself or falls; only then
    /// does the ragdoll take over. Off: it ragdolls at once (or does the ragdoll stumble, <see cref="Stumble"/>).
    /// </summary>
    public bool Stagger { get; set; } = true;
    public float StaggerSeconds { get; set; } = 2.4f;
    /// <summary>Velocity (m/s) the stagger gives the centre of mass per N·s of the blow's impulse over the body's mass
    /// (on top of the balance's own share of the hit), and the least and most it gives.</summary>
    public float StaggerPushShare { get; set; } = 1.5f;
    public float StaggerMinPush { get; set; } = 1.5f;
    public float StaggerMaxPush { get; set; } = 3f;
    /// <summary>Staggers started (tests, debug).</summary>
    public int Staggers { get; private set; }

    private bool TryStartStagger(Entity target, in CharacterHitEvent hit, in HitReactionDecision decision, Vector3 impulse)
    {
        if (!Stagger || (hit.Flags & (HitFlags.Knockdown | HitFlags.Launch | HitFlags.Lethal)) != 0) return false;
        if (!target.Has<CombatMovementComponent>() || !target.Has<RagdollComponent>()) return false;
        ref var rc = ref target.Get<HitReactionComponent>();
        // Hit hard again while already staggering: down it goes.
        if (rc.Staggering || rc.KnockedDown) return false;
        if (decision.EffectiveImpulse >= rc.LaunchThreshold) return false;
        var move = target.Get<CombatMovementComponent>();
        if (!move.Grounded || move.GettingUp || move.Mode == MovementMode.Disabled) return false;
        if (target.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return false;
        if (target.Has<KnockoutComponent>() && target.Get<KnockoutComponent>().State is KnockoutState.Falling or KnockoutState.Out) return false;
        if (target.Has<Asswipe.Shared.Components.Body.NerveComponent>() && target.Get<Asswipe.Shared.Components.Body.NerveComponent>().Collapsed) return false;
        float strength = LimbConditionComponent.GainOf(target);
        if (target.Has<LimbConditionComponent>()) strength *= target.Get<LimbConditionComponent>().StandingLegs;
        strength *= RagdollComponent.ConsciousFactor(target.Get<RagdollComponent>().Consciousness);
        if (strength < 0.3f) return false;
        float mass = MathF.Max(20f, move.Mass);
        Vector3 push = impulse * (StaggerPushShare / mass);
        push.Y = 0f;
        float pushLen = push.Length();
        if (pushLen > 1e-4f) push *= Math.Clamp(pushLen, StaggerMinPush, StaggerMaxPush) / pushLen;
        rc.Staggering = true;
        rc.StaggerLeft = StaggerSeconds;
        rc.StaggerPush += push;
        rc.StaggerFallMuscle = decision.Muscle;
        rc.Poise *= 0.5f;
        Staggers++;
        return true;
    }

    /// <summary>
    /// The ragdoll stumble: a knockdown-level blow turns the body into an active ragdoll that balances on its own legs
    /// (RagdollSystem's capture-point ankle and hip strategies and SIMBICON recovery steps) and falls only if the steps
    /// can't catch it. Ahead of the animated stagger; off, the stagger takes these blows instead.
    /// </summary>
    public bool Stumble { get; set; } = true;
    /// <summary>Longest the body fights to stay up (s); it catches itself or goes down by then.</summary>
    public float StumbleSeconds { get; set; } = 3.2f;
    /// <summary>Share of the blow's limb spin while stumbling (a full spin throws the legs off their steps).</summary>
    public float StumbleLimbImpactShare { get; set; } = 0f;
    /// <summary>Muscle, upright servo (Balance) and standing assist (PoseMatch) at the start, scaled by legs × motor gain.</summary>
    public float StumbleMuscle { get; set; } = 0.9f;
    public float StumbleBalance { get; set; } = 1f;
    public float StumbleAssist { get; set; } = 0.7f;
    /// <summary>Past this lean of the trunk (degrees) or with the hips below this share of their standing height, it gives up.</summary>
    public float StumbleGiveUpTilt { get; set; } = 38f;
    /// <summary>Past <see cref="StumbleGiveUpTilt"/> it falls only once its hips are below this share of their standing
    /// height, or it leans past <see cref="StumbleLostTilt"/> (degrees).</summary>
    public float StumbleLeanSag { get; set; } = 0.85f;
    public float StumbleLostTilt { get; set; } = 55f;
    /// <summary>When the stumble's time runs out, a body leaning less than this (degrees) with its hips up counts as
    /// caught; one mid-step gets this long (s) to put the foot down first.</summary>
    public float StumbleTimeoutTilt { get; set; } = 25f;
    public float StumbleTimeoutGrace { get; set; } = 0.6f;
    public float StumbleGiveUpHeight { get; set; } = 0.55f;
    /// <summary>The legs' push while stumbling: the hips are held up to this share of their standing height, with this
    /// stiffness (1/s²) and damping (1/s), at most this much acceleration (m/s², at full legs and muscle).</summary>
    public float StumbleStandHeight { get; set; } = 0.9f;
    public float StumbleLegStiffness { get; set; } = 120f;
    public float StumbleLegDamping { get; set; } = 10f;
    public float StumbleLegPush { get; set; } = 16f;
    /// <summary>Share of the standing assist the stumble keeps however long it lasts.</summary>
    public float StumbleAssistFloor { get; set; } = 0.6f;
    /// <summary>Caught: trunk within this lean (degrees), hips moving slower than this (m/s), after at least the minimum time.</summary>
    public float StumbleCaughtTilt { get; set; } = 14f;
    public float StumbleCaughtSpeed { get; set; } = 1.1f;
    public float StumbleMinSeconds { get; set; } = 0.6f;
    /// <summary>Height of a foot body's centre over the ground (m), to measure the hips from the feet.</summary>
    public float StumbleFootHeight { get; set; } = 0.06f;
    /// <summary>Blend from the ragdoll back to animation once it has caught itself (s).</summary>
    public float StumbleRecoverySeconds { get; set; } = 0.35f;

    /// <summary>Stumbles that ended on the feet, and ones that ended on the floor (tests, debug).</summary>
    public int StumblesCaught { get; private set; }
    public int StumblesLost { get; private set; }
    /// <summary>Why the last stumble ended on the floor (tests, debug).</summary>
    public string LastStumbleLoss { get; private set; } = "";

    /// <summary>Whether a blow can send the body into the ragdoll stumble: on its feet, awake and strong enough, the floor
    /// under it, and a knockdown its force earned (a forced one: a sweep, a scripted fall, or a launch, goes straight down).</summary>
    /// <summary>Why the last stumble was refused (debug).</summary>
    public string LastStumbleRefusal { get; private set; } = "";

    private bool CanStumble(Entity target, in CharacterHitEvent hit, in HitReactionDecision decision, out float strength, out float hipHeight)
    {
        strength = 0f; hipHeight = 0f;
        if (!Stumble || (hit.Flags & (HitFlags.Knockdown | HitFlags.Launch | HitFlags.Lethal)) != 0) { LastStumbleRefusal = "off or a knockdown/launch hit"; return false; }
        if (!target.Has<HitReactionComponent>() || !target.Has<RagdollComponent>()) { LastStumbleRefusal = "no ragdoll"; return false; }
        var rc = target.Get<HitReactionComponent>();
        if (rc.KnockedDown || rc.Stumbling || rc.Dead || rc.Dying) { LastStumbleRefusal = "already down or stumbling"; return false; }
        if (decision.EffectiveImpulse >= rc.LaunchThreshold) { LastStumbleRefusal = "over the launch line"; return false; }
        if (target.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) { LastStumbleRefusal = "already a ragdoll"; return false; }
        if (target.Has<CombatMovementComponent>())
        {
            var move = target.Get<CombatMovementComponent>();
            if (!move.Grounded || move.GettingUp || move.Mode == MovementMode.Disabled) { LastStumbleRefusal = "not on its feet"; return false; }
        }
        if (target.Has<KnockoutComponent>() && target.Get<KnockoutComponent>().State is KnockoutState.Falling or KnockoutState.Out) { LastStumbleRefusal = "knocked out"; return false; }
        if (target.Has<Asswipe.Shared.Components.Body.NerveComponent>() && target.Get<Asswipe.Shared.Components.Body.NerveComponent>().Collapsed) { LastStumbleRefusal = "collapsed"; return false; }
        strength = LimbConditionComponent.GainOf(target);
        if (target.Has<LimbConditionComponent>()) strength *= target.Get<LimbConditionComponent>().StandingLegs;
        strength *= RagdollComponent.ConsciousFactor(target.Get<RagdollComponent>().Consciousness);
        // Just over the knockdown line it has a real chance; near a launch the legs have little to fight with.
        float margin = Math.Clamp((decision.EffectiveImpulse - rc.KnockdownThreshold) / MathF.Max(1f, rc.LaunchThreshold - rc.KnockdownThreshold), 0f, 1f);
        // The muscles fight just as hard after a big blow (the push it gave is what makes it harder to catch); a body too
        // weak to fight at all (legs, pain, shock) goes straight down.
        if (strength * (1f - 0.5f * margin) < 0.3f) { LastStumbleRefusal = "too weak"; return false; }
        // The bodies are only built in the physics step: measure the hips on the skeleton (it is still where the bodies start).
        SkeletonHierarchy.BuildBoneNameMap(target, _stumbleBones);
        if (!_stumbleBones.TryGetValue("hips", out var hipsBone)) { LastStumbleRefusal = "no hips bone"; return false; }
        Vector3 hips = SkeletonHierarchy.ComputeWorldMatrix(hipsBone).GetTranslation().ToFloat();
        float floor = FloorBelow(hips, out bool found);
        if (!found) { LastStumbleRefusal = "in the air"; return false; } // in the air: nothing to stand on
        hipHeight = hips.Y - floor;
        return true;
    }

    /// <summary>Starts the stumble on a body <see cref="KnockDown"/> has just made an active ragdoll: muscle, the upright
    /// servo and the standing assist back on, so its legs balance it (RagdollSystem) while the blow's push moves it.</summary>
    private void StartStumble(Entity target, in HitReactionDecision decision, float strength, float hipHeight)
    {
        if (!target.Has<HitReactionComponent>() || !target.Has<RagdollComponent>()) return;
        ref var reaction = ref target.Get<HitReactionComponent>();
        reaction.Stumbling = true;
        reaction.StumbleTime = 0f;
        reaction.StumbleDuration = 0f;
        reaction.StumbleSeverity = 0f;
        reaction.StumbleFallMuscle = decision.Muscle;
        reaction.StumbleHipHeight = hipHeight;
        ref var ragdoll = ref target.Get<RagdollComponent>();
        ragdoll.Muscle = MathF.Max(decision.Muscle, StumbleMuscle * strength);
        ragdoll.Balance = StumbleBalance * strength;
        ragdoll.PoseMatch = StumbleAssist * strength;
        Stumbles++;
    }

    /// <summary>Stumbles started (tests, debug).</summary>
    public int Stumbles { get; private set; }

    private float FloorBelow(Vector3 from, out bool found)
    {
        found = Core.WorldQuery.RaycastWorld(from, -Vector3.UnitY, 2.5f, out var hit);
        return found ? from.Y - hit.Distance : from.Y - 1f;
    }

    /// <summary>
    /// One frame of the stumble. The muscles hold the standing pose, the upright servo keeps the pelvis level and the
    /// standing assist (fading) carries the body's weight, while the push still moves it; the arms go out to balance.
    /// Returns true while it is still stumbling or once it has caught itself (and is back on animation).
    /// </summary>
    private bool StepStumble(Entity entity, ref HitReactionComponent reaction, ref RagdollComponent ragdoll, float dt)
    {
        reaction.StumbleTime += dt;
        float t = reaction.StumbleTime;
        bool haveTrunk = _ragdolls.TryGetDynamicBody(entity, "hips", out _, out var hips)
                         & _ragdolls.TryGetDynamicBody(entity, "chest", out _, out var chest);
        if (!haveTrunk)
        {
            // The bodies come in with the next physics step.
            if (t < 0.25f) return true;
            LoseStumble(ref reaction, ref ragdoll);
            return false;
        }
        Vector3 axis = chest - hips;
        float tilt = axis.LengthSquared() > 1e-6f ? MathF.Acos(Math.Clamp(Vector3.Normalize(axis).Y, -1f, 1f)) * 180f / MathF.PI : 90f;
        // Hips over the ground: from the feet when they are simulated (a ray down from the hips can hit the body's own legs).
        float height = hips.Y - FloorBelow(hips, out _);
        if (_ragdolls.TryGetDynamicBody(entity, "foot.L", out _, out var footL) & _ragdolls.TryGetDynamicBody(entity, "foot.R", out _, out var footR))
            height = hips.Y - (MathF.Min(footL.Y, footR.Y) - StumbleFootHeight);
        float speed = _ragdolls.RootBodySpeed(entity);

        // The legs push: while it stumbles the knees bend under the body but extend again to hold the hips up (the pose
        // match alone carries less than the body's weight, so they folded and it sat down where it stood). As strong as
        // the legs, the pain and the consciousness allow.
        float push = LimbConditionComponent.GainOf(entity) * RagdollComponent.ConsciousFactor(ragdoll.Consciousness)
                     * (entity.Has<LimbConditionComponent>() ? entity.Get<LimbConditionComponent>().StandingLegs : 1f);
        float sag = reaction.StumbleHipHeight * StumbleStandHeight - height;
        if (sag > 0f && push > 0f && tilt < StumbleGiveUpTilt)
        {
            _ragdolls.TryGetBodyVelocity(entity, "hips", out var hipVelocity);
            float accel = Math.Clamp(sag * StumbleLegStiffness - hipVelocity.Y * StumbleLegDamping, 0f, StumbleLegPush) * push;
            float dv = accel * dt;
            _ragdolls.AddBodyVelocity(entity, "hips", Vector3.UnitY * dv, Vector3.Zero);
            _ragdolls.AddBodyVelocity(entity, "spine", Vector3.UnitY * dv, Vector3.Zero);
            _ragdolls.AddBodyVelocity(entity, "chest", Vector3.UnitY * dv, Vector3.Zero);
            _ragdolls.AddBodyVelocity(entity, "head", Vector3.UnitY * (dv * 0.7f), Vector3.Zero);
            _ragdolls.AddBodyVelocity(entity, "thigh.L", Vector3.UnitY * (dv * 0.5f), Vector3.Zero);
            _ragdolls.AddBodyVelocity(entity, "thigh.R", Vector3.UnitY * (dv * 0.5f), Vector3.Zero);
        }

        // Tripping: a foot going back into something low (a crate, a step, a body) catches on it while the rest of the
        // body keeps going, and it goes over. A wall (something as high as the hips) it just backs into.
        if (TripOver(entity, ref reaction, hips))
        {
            LastStumbleLoss = "tripped";
            LoseStumble(ref reaction, ref ragdoll);
            return false;
        }

        // Leaning past the line with the hips still up, it is still fighting (a backpedal leans hard): it gives up once the
        // hips sag too, or the lean is past saving.
        bool tooFar = tilt > StumbleGiveUpTilt && (height < reaction.StumbleHipHeight * StumbleLeanSag || tilt > StumbleLostTilt)
                      || height < reaction.StumbleHipHeight * StumbleGiveUpHeight;
        float duration = reaction.StumbleDuration > 0f ? reaction.StumbleDuration : StumbleSeconds;
        bool outOfTime = t >= duration;
        bool weak = LimbConditionComponent.GainOf(entity) * RagdollComponent.ConsciousFactor(ragdoll.Consciousness) < 0.25f;
        bool midStep = _ragdolls.SimbiconOf(entity) is { Phase: not SimbiconPhase.Stand };
        // A light blow is over quickly; a heavy one takes a while to settle.
        float minSeconds = reaction.StumbleSeverity > 0f ? MathF.Min(StumbleMinSeconds, 0.25f + 0.35f * reaction.StumbleSeverity) : StumbleMinSeconds;
        // Time's up but still upright on its legs (still drifting a little, or leaning a touch past the caught line): it has
        // caught itself, it doesn't drop where it stands. It finishes the step it is in first.
        bool steady = outOfTime && !weak && tilt < StumbleTimeoutTilt && height > reaction.StumbleHipHeight * StumbleLeanSag;
        if (steady && midStep && t < duration + StumbleTimeoutGrace) outOfTime = false;
        if (!midStep && !weak && (steady || t >= minSeconds && tilt < StumbleCaughtTilt && speed < StumbleCaughtSpeed))
        {
            // Caught itself: back on its feet and on animation from where the body is.
            StumblesCaught++;
            reaction.Stumbling = false;
            reaction.KnockedDown = false;
            reaction.HeldDown = false;
            reaction.StillTime = 0f;
            ragdoll.Muscle = reaction.RestoreMuscle; ragdoll.Balance = reaction.RestoreBalance; ragdoll.PoseMatch = reaction.RestorePoseMatch;
            if (entity.Has<TransformComponent>())
            {
                ref var transform = ref entity.Get<TransformComponent>();
                var p = transform.Position;
                transform.Position = new Silk.NET.Maths.Vector3D<double>(hips.X, p.Y, hips.Z);
                if (!entity.Has<TransformDirtyComponent>()) AddComponent(entity, new TransformDirtyComponent());
            }
            _ragdolls.ExitRagdoll(entity, StumbleRecoverySeconds);
            return true;
        }
        if (tooFar || outOfTime || weak)
        {
            LastStumbleLoss = $"tilt {tilt:0}°, hips {height:0.00}/{reaction.StumbleHipHeight:0.00} m, {t:0.00} s{(weak ? ", too weak" : "")}";
            LoseStumble(ref reaction, ref ragdoll);
            return false;
        }

        // The assist fades: the longer it takes, the more the legs have to do on their own.
        // It never fades below StumbleAssistFloor: the legs bend under the body, they don't fold (that read as standing there
        // and flopping over instead of stepping).
        float fade = MathF.Max(StumbleAssistFloor, 1f - t / duration);
        float legs = LimbConditionComponent.GainOf(entity) * (entity.Has<LimbConditionComponent>() ? entity.Get<LimbConditionComponent>().StandingLegs : 1f);
        ragdoll.PoseMatch = MathF.Min(ragdoll.PoseMatch, StumbleAssist * fade * Math.Clamp(legs, 0.3f, 1f));
        return true;
    }

    /// <summary>Tripping: how far ahead of a foot (m, along the way the body moves) something catches it, at what height over
    /// the foot the ray runs, how fast the hips must be moving (m/s), and the shove the upper body gets over it (m/s).</summary>
    public float TripReach { get; set; } = 0.3f;
    public float TripHeight { get; set; } = 0.12f;
    public float TripMinSpeed { get; set; } = 0.3f;
    public float TripTopple { get; set; } = 1.6f;
    /// <summary>Trips so far (tests, debug).</summary>
    public int Trips { get; private set; }

    private bool TripOver(Entity entity, ref HitReactionComponent reaction, Vector3 hips)
    {
        if (!_ragdolls.TryGetBodyVelocity(entity, "hips", out var v)) return false;
        Vector3 dir = new(v.X, 0f, v.Z);
        float speed = dir.Length();
        if (speed < TripMinSpeed) return false;
        dir /= speed;
        foreach (var foot in FeetBones)
        {
            if (!_ragdolls.TryGetDynamicBody(entity, foot, out _, out var at)) continue;
            Vector3 from = at + Vector3.UnitY * TripHeight;
            if (!Core.WorldQuery.RaycastWorld(from, dir, TripReach, out var low)) continue;
            if (MathF.Abs(low.Normal.Y) > 0.6f) continue; // a slope or a step's top, not something in the way
            // Something as high as the hips is a wall: it backs into it, it doesn't go over it.
            Vector3 high = new(at.X, hips.Y + 0.1f, at.Z);
            if (Core.WorldQuery.RaycastWorld(high, dir, TripReach + 0.4f, out _)) continue;
            Trips++;
            reaction.Tripped = true;
            reaction.TripTime = 0f;
            reaction.StumbleDirection = dir;
            // The foot stops against it; the rest of the body carries on and goes over.
            _ragdolls.TryGetBodyVelocity(entity, foot, out var fv);
            _ragdolls.AddBodyVelocity(entity, foot, new Vector3(-fv.X, 0f, -fv.Z), Vector3.Zero);
            Vector3 shove = dir * TripTopple;
            _ragdolls.AddBodyVelocity(entity, "chest", shove, Vector3.Zero);
            _ragdolls.AddBodyVelocity(entity, "head", shove, Vector3.Zero);
            _ragdolls.AddBodyVelocity(entity, "spine", shove * 0.6f, Vector3.Zero);
            return true;
        }
        return false;
    }

    private static readonly string[] FeetBones = { "foot.L", "foot.R" };
    private static readonly string[] StumbleBodies = { "hips", "spine", "chest", "neck", "head", "thigh.L", "thigh.R", "upper_arm.L", "upper_arm.R" };

    private void LoseStumble(ref HitReactionComponent reaction, ref RagdollComponent ragdoll)
    {
        StumblesLost++;
        reaction.Falling = true;
        reaction.TripTime = 0f;
        reaction.Stumbling = false;
        reaction.StillTime = 0f;
        ragdoll.Muscle = reaction.StumbleFallMuscle;
        ragdoll.Balance = 0f;
        ragdoll.PoseMatch = 0f;
    }

    /// <summary>Goes limp now (pushed by <paramref name="impulse"/> at the hit, if any).</summary>
    private void Die(Entity target, in CharacterHitEvent hit, Vector3 impulse)
    {
        ref var reaction = ref target.Get<HitReactionComponent>();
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
            if (reaction.Dying) { UpdateDying(entity, ref reaction, deltaTime); continue; }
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
        StepCatch(entity, ref reaction, ref ragdoll, dt);
        if (reaction.Stumbling)
        {
            // Still fighting to stay up: no getting-up logic until it has either caught itself or gone down.
            if (StepStumble(entity, ref reaction, ref ragdoll, dt)) return;
            if (!entity.Has<HitReactionComponent>() || !entity.Get<HitReactionComponent>().KnockedDown) return;
            reaction.DownTime = 0f;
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

        // Muscle comes back while lying there (dazed -> bracing), which also damps the tumble, but only up to a resting
        // tone: the pose the motors track while down is still the standing one underneath (the down reactions, the clutch and
        // the self-righting raise it themselves for their own poses), and full muscle toward it held the body stiff as a
        // plank on the floor, arms up in the guard.
        float tone = MathF.Min(reaction.RestoreMuscle, DownRestingMuscle);
        if (ragdoll.Muscle < tone) ragdoll.Muscle = MathF.Min(tone, ragdoll.Muscle + dt * 0.25f);
        else ragdoll.Muscle = MathF.Max(tone, ragdoll.Muscle - dt * 0.5f);

        float rootSpeed = _ragdolls.RootBodySpeed(entity);
        reaction.StillTime = rootSpeed < 0.3f ? reaction.StillTime + dt : 0f;
        // Held down by the nerves (fainted, collapsed under pain): no getting up, quick or not, until they let go.
        if (reaction.HeldDown) { reaction.DownTime = 0f; return; }

        // Overgrowth: the roll key, jump or a movement key pops a knocked-down character straight back up and rolls it clear,
        // once it has been down a moment and is no longer tumbling hard.
        if (entity.Has<CombatMovementComponent>())
        {
            ref var move = ref entity.Get<CombatMovementComponent>();
            // Hurt, it takes longer to scramble up, and a body too weak (bad legs, pain, shock) can't spring up at all.
            var cond = entity.Has<LimbConditionComponent>() ? entity.Get<LimbConditionComponent>() : new LimbConditionComponent { MotorGain = 1f };
            float strong = cond.StandingLegs * cond.MotorGain;
            float delay = move.QuickGetUpDelay / MathF.Max(0.4f, strong);
            if (move.GetUpRequested && strong >= QuickGetUpMinStrength && reaction.DownTime >= delay && rootSpeed < QuickGetUpMaxSpeed)
            {
                move.GetUpRequested = false;
                move.PendingRoll = true;
                GetUp(entity, ref reaction, QuickRecoverySeconds);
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
                if (!Struggle || reaction.StillTime < reaction.GetUpDelay || reaction.StruggleRest > 0f || !entity.Has<CombatMovementComponent>()
                    || StandingStrength(entity) < StruggleMinStrength)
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
            if (reaction.RightingTime < StruggleSeconds) return;
            if (able) { reaction.Struggling = false; GetUp(entity, ref reaction, RightedRecoverySeconds); return; }
            // It didn't make it: back down, a breather, and again.
            StruggleFails++;
            reaction.Struggling = false;
            reaction.RightingTime = 0f;
            reaction.Righting = 0f;
            reaction.RightingRoll = false;
            _rightingBase.Remove(entity);
            reaction.StillTime = 0f;
            reaction.StruggleRest = StruggleRestMin + (StruggleRestMax - StruggleRestMin) * Random.Shared.NextSingle();
            return;
        }

        if (reaction.StillTime >= reaction.GetUpDelay || reaction.DownTime > 8f || reaction.RightingTime > 0f)
        {
            // First the body rights itself with its own muscles (rolls over, gets its arms and knees under it, pushes up),
            // so the get-up starts from where it really is instead of blending up off the floor.
            if (SelfRighting && reaction.RightingTime < RightingSeconds && entity.Has<CombatMovementComponent>())
            {
                StepRighting(entity, ref reaction, ref ragdoll, dt);
                return;
            }
            GetUp(entity, ref reaction, reaction.RightingTime > 0f ? RightedRecoverySeconds : 0.7f);
        }
    }

    /// <summary>Legs × motor gain a body needs to try getting up (above BalanceSystem's collapse line, with a margin).</summary>
    public float GetUpMinStrength { get; set; } = 0.28f;

    private bool AbleToStand(Entity entity) => StandingStrength(entity) >= GetUpMinStrength;

    /// <summary>What the body has to stand with: the legs it can stand on (mostly the better one: it gets up and limps on
    /// one good leg) times the pain's motor gain.</summary>
    public static float StandingStrength(Entity entity)
    {
        if (!entity.Has<LimbConditionComponent>()) return 1f;
        var cond = entity.Get<LimbConditionComponent>();
        return cond.StandingLegs * cond.MotorGain;
    }

    /// <summary>
    /// The struggle of a body too weak to get up: on, the least strength that still tries (below it, it lies still), how
    /// long each try lasts (s) and the rest between tries (s, at random in the range).
    /// </summary>
    public bool Struggle { get; set; } = true;
    public float StruggleMinStrength { get; set; } = 0.04f;
    public float StruggleSeconds { get; set; } = 1.6f;
    public float StruggleRestMin { get; set; } = 1.2f;
    public float StruggleRestMax { get; set; } = 3f;
    /// <summary>Tries to get up by a body too weak to, and the ones that failed (tests, debug).</summary>
    public int Struggles { get; private set; }
    public int StruggleFails { get; private set; }

    /// <summary>Self-righting before a get-up: on, how long it takes, the muscle it rights with, the roll's spin (rad/s),
    /// the push-off (m/s² at full muscle), the share of face-up bodies that roll onto their front first, and the blend
    /// into the get-up after it (shorter: the body is already in the get-up's pose).</summary>
    public bool SelfRighting { get; set; } = true;
    public float RightingSeconds { get; set; } = 1.0f;
    public float RightingMuscle { get; set; } = 0.8f;
    public float RightingRollSpeed { get; set; } = 5f;
    public float PushOffAcceleration { get; set; } = 7f;

    /// <summary>How high (m) the push-off lifts the chest off where it lay: onto the elbows face up, hands and knees face down.</summary>
    public float RightingLift { get; set; } = 0.25f;

    private readonly Dictionary<Entity, float> _rightingBase = new();
    public float RollOverChance { get; set; } = 0.5f;
    public float RightedRecoverySeconds { get; set; } = 0.45f;
    /// <summary>Self-rightings so far (tests): rolled over first, and in all.</summary>
    public int Rightings { get; private set; }
    public int RollOvers { get; private set; }

    private static readonly string[] TrunkBones = { "hips", "spine", "chest" };

    private void StepRighting(Entity entity, ref HitReactionComponent reaction, ref RagdollComponent ragdoll, float dt)
    {
        Vector3 up = entity.Has<TransformComponent>() ? Vector3.Normalize(Vector3.Transform(Vector3.UnitY, entity.Get<TransformComponent>().Rotation)) : Vector3.UnitY;
        if (reaction.RightingTime <= 0f)
        {
            Rightings++;
            reaction.RightingKind = TryLyingFacing(entity, up, out var kind, out _) ? kind : GetUpKind.FaceDown;
            // Face up, it may roll over onto its front to come up from hands and knees.
            reaction.RightingRoll = reaction.RightingKind == GetUpKind.FaceUp && Random.Shared.NextSingle() < RollOverChance;
            if (reaction.RightingRoll) { reaction.RightingKind = GetUpKind.FaceDown; RollOvers++; }
        }
        reaction.RightingTime += dt;
        float t = reaction.RightingTime;
        float w = Math.Clamp(t / 0.35f, 0f, 1f);
        reaction.Righting = w * w * (3f - 2f * w);
        // The muscles take hold (as much as the body's state allows). Struggling, the legs give out under it: it gets
        // part of the way up and no further.
        float gain = LimbConditionComponent.GainOf(entity);
        if (reaction.Struggling) gain *= Math.Clamp(StandingStrength(entity) / MathF.Max(0.05f, GetUpMinStrength), 0.35f, 1f);
        ragdoll.Muscle = MathF.Max(ragdoll.Muscle, RightingMuscle * gain * reaction.Righting);

        // The roll: the trunk turns over about its own length.
        if (reaction.RightingRoll && t < 0.45f && _ragdolls.TryGetDynamicBody(entity, "hips", out _, out var hips)
            && _ragdolls.TryGetDynamicBody(entity, "chest", out _, out var chest))
        {
            Vector3 axis = chest - hips;
            if (axis.LengthSquared() > 1e-4f)
            {
                axis = Vector3.Normalize(axis);
                Vector3 spin = axis * (RightingRollSpeed * gain * dt / 0.45f);
                foreach (var b in TrunkBones) _ragdolls.AddBodyVelocity(entity, b, Vector3.Zero, spin);
            }
        }
        // The push-off: arms (and knees) under it, the trunk comes up off the floor. A lift toward a height over where the
        // chest lay, carrying its own weight (gravity) plus PushOffAcceleration of drive, as strong as the body's muscle.
        if (_ragdolls.TryGetDynamicBody(entity, "chest", out _, out var chestAt))
        {
            float height = Vector3.Dot(chestAt, up);
            if (t <= 0.35f || !_rightingBase.ContainsKey(entity)) _rightingBase[entity] = height;
            if (t > 0.35f)
            {
                bool faceUp = reaction.RightingKind == GetUpKind.FaceUp;
                float lift = RightingLift * (faceUp ? 0.7f : 1f);
                float rise = height - _rightingBase[entity];
                _ragdolls.TryGetBodyVelocity(entity, "chest", out var vel);
                float wantSpeed = Math.Clamp((lift - rise) * 6f, -0.5f, 1.2f);
                float accel = 9.81f + Math.Clamp((wantSpeed - Vector3.Dot(vel, up)) * 12f, -PushOffAcceleration, PushOffAcceleration);
                float dv = MathF.Max(0f, accel) * gain * reaction.Righting * dt;
                _ragdolls.AddBodyVelocity(entity, "chest", up * dv, Vector3.Zero);
                _ragdolls.AddBodyVelocity(entity, "spine", up * (dv * 0.7f), Vector3.Zero);
                if (!faceUp) _ragdolls.AddBodyVelocity(entity, "hips", up * (dv * 0.6f), Vector3.Zero);
            }
        }
    }

    /// <summary>Root body speed (m/s) under which a quick get-up is allowed.</summary>
    public const float QuickGetUpMaxSpeed = 4f;
    /// <summary>Legs × motor gain (LimbConditionComponent) needed for the quick get-up; weaker, it waits for the slow one.</summary>
    public const float QuickGetUpMinStrength = 0.45f;
    /// <summary>Blend back to animation for a quick get-up (a normal get-up takes 0.7 s).</summary>
    public const float QuickRecoverySeconds = 0.3f;

    /// <summary>Moves the character to where its pelvis landed (along the ground plane) and blends back to animation.</summary>
    /// <remarks>Do not use <paramref name="reaction"/> after this returns: the entity may have moved storage.</remarks>
    public void GetUp(Entity entity, ref HitReactionComponent reaction, float recoverySeconds = 0.7f)
    {
        bool quick = recoverySeconds <= QuickRecoverySeconds + 1e-3f;
        GetUpKind kind = GetUpKind.None;
        reaction.KnockedDown = false;
        reaction.RightingTime = 0f;
        reaction.Righting = 0f;
        reaction.RightingRoll = false;
        reaction.Struggling = false;
        _rightingBase.Remove(entity);
        reaction.SelfRagdoll = false;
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
            // Which way it lies picks the get-up key, and the body turns to line up with it: face down it faces the way its
            // head points (up from hands and knees), face up the way its feet point (sitting up toward them).
            if (!quick && TryLyingFacing(entity, up, out kind, out Vector3 heading))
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
            CombatMovementSystem.BeginGetUp(ref entity.Get<CombatMovementComponent>(), quick, recoverySeconds, kind);
        if (entity.Has<RagdollComponent>())
        {
            ref var ragdoll = ref entity.Get<RagdollComponent>();
            ragdoll.Muscle = muscle;
            ragdoll.Balance = balance;
            ragdoll.PoseMatch = poseMatch;
        }
    }

    /// <summary>The get-up picked last (tests, debug).</summary>
    public GetUpKind LastGetUpKind { get; private set; }

    /// <summary>
    /// How the ragdoll lies: the pelvis' front (from the hip sockets and the spine) toward the floor is face down, toward the
    /// sky face up. <paramref name="heading"/> is the ground direction the body should face to get up that way.
    /// </summary>
    public bool TryLyingFacing(Entity rig, Vector3 up, out GetUpKind kind, out Vector3 heading)
    {
        kind = GetUpKind.None; heading = Vector3.Zero;
        _boneLookup.Clear();
        SkeletonHierarchy.BuildBoneNameMap(rig, _boneLookup);
        if (!_boneLookup.TryGetValue("hips", out var hips) || !_boneLookup.TryGetValue("thigh.L", out var thighL)
            || !_boneLookup.TryGetValue("thigh.R", out var thighR)) return false;
        Entity upper = _boneLookup.TryGetValue("chest", out var c) ? c : _boneLookup.TryGetValue("spine", out var sp) ? sp : Entity.Null;
        if (upper == Entity.Null) return false;
        Vector3 P(Entity b) => SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation().ToFloat();
        Vector3 left = P(thighL) - P(thighR);
        Vector3 along = P(upper) - P(hips);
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

    private readonly Dictionary<string, Entity> _boneLookup = new(StringComparer.Ordinal);

    /// <summary>
    /// The ragdoll key: goes limp on the spot (an active ragdoll with no muscle that stays down), and a second press gets
    /// up again through the face-down or face-up get-up.
    /// </summary>
    public void ToggleRagdoll(Entity entity)
    {
        if (!SkeletonHierarchy.IsAlive(entity) || !entity.Has<RagdollComponent>()) return;
        if (entity.Has<HitReactionComponent>() && entity.Get<HitReactionComponent>().KnockedDown)
        {
            ref var r = ref entity.Get<HitReactionComponent>();
            if (r.Dead) return;
            if (!r.SelfRagdoll) return; // knocked down by something else: the usual get-up rules apply
            r.SelfRagdoll = false;
            GetUp(entity, ref r);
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
        reaction.Dead = false;
        reaction.Dying = false;
        reaction.KnockedDown = false;
        reaction.SelfRagdoll = false;
        reaction.Struggling = false;
        reaction.StruggleRest = 0f;
        reaction.HeadRung = false;
        reaction.RightingTime = 0f;
        reaction.Righting = 0f;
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
        // Self-righting: the muscles' target is the get-up's own starting pose (hands and knees, or sitting up).
        if (ev.Stage == PoseEvaluationStage.Overlay && ev.RootEntity.Has<HitReactionComponent>())
        {
            var r = ev.RootEntity.Get<HitReactionComponent>();
            if (r.KnockedDown && r.Righting > 0.001f)
                ev.BlendPose(r.RightingKind == GetUpKind.FaceUp ? "GetUp_FaceUp" : "GetUp_FaceDown", r.Righting);
            if (r.KnockedDown && r.Stumbling) PoseStumble(ev, r.StumbleTime);
            if (r.KnockedDown && r.Catch > 0.01f) PoseCatch(ev, r);
        }
        if (ev.Stage != PoseEvaluationStage.Overlay || !_flinches.TryGetValue(ev.RootEntity, out var flinch)) return;
        // Fully ragdolled the flinch has no business in the motors' target (the hit already moved the bodies).
        if (ev.RootEntity.Has<RagdollComponent>() && ev.RootEntity.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return;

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

    private readonly Dictionary<string, Entity> _stumbleBones = new(StringComparer.Ordinal);

    /// <summary>Stumbling: the arms thrown out wide for balance (windmilling a little) and the knees bent to catch the weight.</summary>
    private void PoseStumble(in PoseEvaluationEvent ev, float t)
    {
        Entity rig = ev.RootEntity;
        SkeletonHierarchy.BuildBoneNameMap(rig, _stumbleBones);
        float w = Math.Clamp(t / 0.12f, 0f, 1f);
        const float deg = MathF.PI / 180f;
        float wave = MathF.Sin(t * 11f) * 20f;
        if (_stumbleBones.TryGetValue("upper_arm.L", out var ul))
            RigPoseMath.RotateBoneInCharSpace(rig, ul, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -(70f + wave) * w * deg));
        if (_stumbleBones.TryGetValue("upper_arm.R", out var ur))
            RigPoseMath.RotateBoneInCharSpace(rig, ur, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (70f - wave) * w * deg));
        foreach (var (thigh, shin) in new[] { ("thigh.L", "shin.L"), ("thigh.R", "shin.R") })
        {
            if (_stumbleBones.TryGetValue(thigh, out var th))
                RigPoseMath.RotateBoneInCharSpace(rig, th, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 18f * w * deg));
            if (_stumbleBones.TryGetValue(shin, out var sh))
                RigPoseMath.RotateBoneInCharSpace(rig, sh, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -30f * w * deg));
        }
    }

    /// <summary>
    /// Catching the fall: the arms go out the way the body is going over, straight out in front (<see cref="CatchPose"/>)
    /// falling forward, reaching back and down falling backward, the near arm out falling sideways. It starts as the
    /// stumble's lean passes <see cref="CatchFromTilt"/> and holds while the body falls, for <see cref="CatchSeconds"/>
    /// after a lost stumble or a trip. The ragdoll's motors track it, so the hands really meet the floor first.
    /// </summary>
    public string CatchPose { get; set; } = "Fall_Brace";
    public float CatchFromTilt { get; set; } = 14f;
    public float CatchSeconds { get; set; } = 1.2f;
    public float CatchBackDegrees { get; set; } = 75f;
    public float CatchSideDegrees { get; set; } = 70f;
    public float CatchMuscle { get; set; } = 0.55f;

    /// <summary>The falling direction and how much the arms catch (0..1), each frame of a stumble or the fall after it.</summary>
    private void StepCatch(Entity entity, ref HitReactionComponent reaction, ref RagdollComponent ragdoll, float dt)
    {
        float want = 0f;
        Vector3 dir = reaction.StumbleDirection;
        if (_ragdolls.TryGetDynamicBody(entity, "hips", out _, out var hips) && _ragdolls.TryGetDynamicBody(entity, "chest", out _, out var chest))
        {
            Vector3 lean = chest - hips; lean.Y = 0f;
            Vector3 axis = chest - hips;
            float tilt = axis.LengthSquared() > 1e-6f ? MathF.Acos(Math.Clamp(Vector3.Normalize(axis).Y, -1f, 1f)) * 180f / MathF.PI : 0f;
            if (lean.LengthSquared() > 1e-4f) dir = Vector3.Normalize(lean);
            if (reaction.Stumbling)
                want = Math.Clamp((tilt - CatchFromTilt) / MathF.Max(1f, StumbleGiveUpTilt - CatchFromTilt), 0f, 1f);
        }
        if (reaction.Falling || reaction.Tripped)
        {
            reaction.TripTime += dt;
            bool moving = _ragdolls.RootBodySpeed(entity) > 0.4f;
            if (reaction.TripTime < CatchSeconds && (moving || reaction.TripTime < 0.4f)) want = 1f;
            else { reaction.Falling = false; reaction.Tripped = false; }
        }
        float awake = RagdollComponent.ConsciousFactor(ragdoll.Consciousness) * LimbConditionComponent.GainOf(entity);
        want *= Math.Clamp(awake * 1.5f, 0f, 1f);
        reaction.CatchDirection = dir;
        reaction.Catch += (want - reaction.Catch) * MathF.Min(1f, dt * (want > reaction.Catch ? 14f : 4f));
        if (reaction.Catch > 0.05f) ragdoll.Muscle = MathF.Max(ragdoll.Muscle, CatchMuscle * reaction.Catch * awake);
    }

    private void PoseCatch(in PoseEvaluationEvent ev, in HitReactionComponent r)
    {
        Entity rig = ev.RootEntity;
        if (!rig.Has<TransformComponent>()) return;
        Vector3 local = Vector3.Transform(r.CatchDirection, Quaternion.Inverse(rig.Get<TransformComponent>().Rotation)); // +Z forward, +X left
        float w = Math.Clamp(r.Catch, 0f, 1f);
        float fwd = local.Z, left = local.X;
        float len = MathF.Sqrt(fwd * fwd + left * left);
        if (len < 1e-3f) { fwd = -1f; left = 0f; len = 1f; } // no lean yet: a blow sends it back
        fwd /= len; left /= len;
        SkeletonHierarchy.BuildBoneNameMap(rig, _stumbleBones);
        const float deg = MathF.PI / 180f;
        if (fwd > 0f) ev.BlendPose(CatchPose, w * fwd);
        if (fwd < 0f)
        {
            // Backward: both arms reach back and down behind the hips, elbows nearly straight.
            float back = CatchBackDegrees * w * -fwd;
            if (_stumbleBones.TryGetValue("upper_arm.L", out var ul)) RigPoseMath.RotateBoneInCharSpace(rig, ul, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -back * deg) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -15f * w * deg));
            if (_stumbleBones.TryGetValue("upper_arm.R", out var ur)) RigPoseMath.RotateBoneInCharSpace(rig, ur, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -back * deg) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 15f * w * deg));
        }
        if (MathF.Abs(left) > 0.2f)
        {
            // Sideways: the arm on that side goes out to meet the floor.
            float side = CatchSideDegrees * w * MathF.Abs(left);
            if (left > 0f && _stumbleBones.TryGetValue("upper_arm.L", out var ul)) RigPoseMath.RotateBoneInCharSpace(rig, ul, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -side * deg));
            if (left < 0f && _stumbleBones.TryGetValue("upper_arm.R", out var ur)) RigPoseMath.RotateBoneInCharSpace(rig, ur, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * deg));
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
