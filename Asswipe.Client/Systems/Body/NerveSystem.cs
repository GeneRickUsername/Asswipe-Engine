using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Events.Roll;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Pain, consciousness and the body's reactions to them, for characters with a <see cref="NerveComponent"/>:
/// <list type="bullet">
/// <item><b>Pain</b> is a state, not a scale: a hit whose damage is over Constitution × 0.02 rolls
/// (<see cref="PainRule"/>, dice from <see cref="RollSystem"/>). The result is no pain, in pain for 5 × the difference
/// seconds, or (a penetrating roll) knocked out for 10 × the difference seconds. <see cref="PainThresholdEvent"/> and
/// <see cref="PainLineEvent"/> let modifiers change the numbers.</item>
/// <item><b>Oxygen</b>: under 20% oxygen (divided by Constitution / 1001) a penetrating d20 is rolled every 10 s against
/// Constitution × 0.01; over the line is a knockout of 5 × the difference seconds.</item>
/// <item><b>Unconscious</b>: not dead. An upright body goes straight into balancing (HitReactionSystem) on muscle that starts
/// at 80% and ramps to 0% over Constitution × 0.01 seconds; one that falls stays down until it wakes.</item>
/// <item><b>In pain</b>: no walking or acting. The body balances while its muscle fades from 100% to 80%, over 20 down to
/// 2 seconds (a second faster for each point the roll is over the line), then it goes down, holding the hurt place
/// (NerveSystem.Clutch.cs) and thrashing its legs and spine, and stays down until the pain is over.</item>
/// </list>
/// Runs at Main / -53, before AnimationEvaluationSystem (-50), whose Overlay and IkOverrides stages apply the clutch.
/// </summary>
public sealed partial class NerveSystem : EntitySystem
{
    [Dependency] private HitReactionSystem _reactions = default!;
    [Dependency] private BodySystem _body = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -53;

    /// <summary>Share the organs' efficiency drops by while the body is in pain (before each organ's own sensitivity).</summary>
    public float ShockOnPain { get; set; } = 0.5f;
    /// <summary>Muscle of a requested ragdoll (RequestRagdoll).</summary>
    public float PainRagdollMuscle { get; set; } = 0.25f;
    /// <summary>Muscle a body in pain has faded to when it goes down.</summary>
    public float PainMuscle { get; set; } = 0.8f;
    /// <summary>Longest and shortest seconds that fade takes; each point the pain roll is over the line takes one off.</summary>
    public float PainFadeSlowest { get; set; } = 20f;
    public float PainFadeFastest { get; set; } = 2f;
    /// <summary>Muscle an unconscious body starts with (share of full), which ramps down to nothing over Constitution × 0.01 s.</summary>
    public float UnconsciousMuscle { get; set; } = 0.8f;
    /// <summary>Oxygen under which the oxygen roll runs (at baseline Constitution; a tougher body has a lower line), and
    /// seconds between those rolls.</summary>
    public float OxygenLine { get; set; } = 0.2f;
    public float OxygenRollSeconds { get; set; } = 10f;
    /// <summary>Seconds of knockout per point the oxygen roll is over the line.</summary>
    public float OxygenKnockoutPerPoint { get; set; } = 5f;

    /// <summary>Pain results rolled so far, by outcome (tests, debug).</summary>
    public int PainRolls { get; private set; }
    public PainResult LastPain { get; private set; }
    public PainResult LastOxygenRoll { get; private set; }

    private readonly QueryDescription _query = new QueryDescription().WithAll<NerveComponent>();
    private readonly List<Entity> _scratch = new();
    private readonly Dictionary<Entity, (Vector3D<double> Point, Vector3 Direction, string Bone)> _lastHit = new();

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        _scratch.Clear();
        Core.World.Query(in _query, (Entity e) => _scratch.Add(e));
        foreach (var rig in _scratch) Step(rig, deltaTime);
    }

    private void Step(Entity rig, float dt)
    {
        bool dead = rig.Has<DeadComponent>();
        float oxygen = rig.Has<CirculationComponent>() ? rig.Get<CirculationComponent>().Oxygen : 1f;

        float pending = rig.Get<NerveComponent>().PendingPain;
        if (pending > 0f)
        {
            rig.Get<NerveComponent>().PendingPain = 0f;
            RollPain(rig, pending, null);
        }
        if (!dead) StepOxygen(rig, oxygen, dt);

        ref var n = ref rig.Get<NerveComponent>();
        n.Daze = MathF.Max(0f, n.Daze - dt * 0.08f);
        n.ForcedDown = MathF.Max(0f, n.ForcedDown - dt);
        if (dead) { n.PainLeft = 0f; n.UnconsciousLeft = 0f; }
        n.PainLeft = MathF.Max(0f, n.PainLeft - dt);
        n.UnconsciousLeft = MathF.Max(0f, n.UnconsciousLeft - dt);
        n.UnconsciousElapsed = n.Unconscious ? n.UnconsciousElapsed + dt : 0f;
        if (!n.InPain) { n.PainWeakness = 0f; n.PainFadeSeconds = 0f; }
        else n.PainWeakness = MathF.Min(1f, n.PainWeakness + dt / (n.PainFadeSeconds > 0f ? n.PainFadeSeconds : PainFadeSlowest));
        n.Consciousness = dead || n.Unconscious ? 0f : 1f;
        // Maneuverability: pain takes 20% off movement and 50% off limb speed, and the brain's integrity (1 whole, no
        // minimum) multiplies both. Everything multiplies.
        float brain = Math.Clamp(_body.Function(rig, OrganKind.Brain), 0f, 1f);
        // Limbs draw oxygen from the blood: tired ones (LimbConditionSystem's availability) are one more multiplier.
        float tired = rig.Has<LimbConditionComponent>() ? rig.Get<LimbConditionComponent>().Availability : 1f;
        n.MoveScale = (n.InPain ? 0.8f : 1f) * brain * tired;
        n.LimbSpeedScale = (n.InPain ? 0.5f : 1f) * brain * tired;
        // Pain shock: while in pain the organs work worse (the heart pumps weaker, the lungs breathe less, ...).
        n.Shock = dead || !n.InPain ? 0f : ShockOnPain;

        PressClutch(rig, ref n, dead);
        StepClutch(rig, ref n, dt, dead);

        bool unconscious = n.Unconscious;
        float ramp = MathF.Max(0.1f, AttributesComponent.ConstitutionScoreOf(rig) * PainRule.LinePerConstitution);
        // Pain weakens the body a little and then it gives out; a knockout takes all of its muscle.
        bool failing = n.InPain || unconscious;
        float muscle = dead ? 0f
            : unconscious ? UnconsciousMuscle * MathF.Max(0f, 1f - n.UnconsciousElapsed / ramp)
            : 1f - (1f - PainMuscle) * n.PainWeakness;
        bool givenOut = n.PainGivenOut;
        bool wantDown = !dead && (n.ForcedDown > 0f || givenOut);
        bool hold = !dead && (n.InPain || unconscious || n.ForcedDown > 0f);
        bool balance = failing && !dead;
        bool knockedDown = rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().KnockedDown;

        if (wantDown && !knockedDown)
        {
            // KnockDown may add components (storage moves): no NerveComponent ref after this call.
            _reactions.KnockDown(rig, PainRagdollMuscle);
            knockedDown = rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().KnockedDown;
        }
        else if (balance && !knockedDown && rig.Has<RagdollComponent>() && rig.Get<RagdollComponent>().Mode == RagdollMode.Animated)
        {
            // In pain or out cold on its feet: it goes straight into balancing, and falls when the muscle gives out.
            _reactions.BeginBalancing(rig);
            knockedDown = rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().KnockedDown;
        }

        ref var nerve = ref rig.Get<NerveComponent>();
        nerve.Down = knockedDown && hold;
        if (rig.Has<HitReactionComponent>())
            rig.Get<HitReactionComponent>().HeldDown = knockedDown && hold;
        if (rig.Has<RagdollComponent>())
            rig.Get<RagdollComponent>().Consciousness = muscle;
    }

    /// <summary>
    /// Under the oxygen line (20%, divided by Constitution / 1001) a penetrating d20 is rolled every
    /// <see cref="OxygenRollSeconds"/>; over Constitution × 0.01 knocks the body out for 5 × the difference seconds.
    /// </summary>
    private void StepOxygen(Entity rig, float oxygen, float dt)
    {
        float constitution = AttributesComponent.ConstitutionScoreOf(rig);
        float line = OxygenLine / MathF.Max(0.05f, constitution / AttributesComponent.Baseline);
        if (oxygen >= line) { rig.Get<NerveComponent>().OxygenTimer = OxygenRollSeconds; return; }
        float timer = rig.Get<NerveComponent>().OxygenTimer;
        if (timer <= 0f) timer = OxygenRollSeconds;
        timer -= dt;
        if (timer > 0f) { rig.Get<NerveComponent>().OxygenTimer = timer; return; }
        timer += OxygenRollSeconds;

        var lineEvent = new PainLineEvent { Target = rig, Line = constitution * PainRule.LinePerConstitution };
        EventBus.Send(ref lineEvent);
        var dice = RollRules.For(rig, default, RollKind.Oxygen);
        ref var n = ref rig.Get<NerveComponent>();
        n.OxygenTimer = timer;
        var random = n.Random;
        float roll = dice.Roll(ref random, out _, out int natural, SeedOf(rig));
        bool penetrated = dice.IsCrit(natural);
        n.Random = random;
        float difference = roll - lineEvent.Line;
        var oxygenContest = new ContestRollEvent { Kind = ContestKind.Attribute, First = rig, FirstValue = roll, SecondValue = lineEvent.Line };
        EventBus.Send(ref oxygenContest);
        LastOxygenRoll = new PainResult(difference > 0f ? PainOutcome.Unconscious : PainOutcome.None, difference > 0f ? OxygenKnockoutPerPoint * difference : 0f, roll, lineEvent.Line, penetrated);
        if (difference > 0f) Knockout(ref n, OxygenKnockoutPerPoint * difference);
    }

    private static uint SeedOf(Entity rig) => SharedRandom.Hash(0x9A1Du, (uint)rig.Id) | 1u;

    private static void Knockout(ref NerveComponent n, float seconds)
    {
        if (!n.Unconscious) n.UnconsciousElapsed = 0f;
        n.UnconsciousLeft = MathF.Max(n.UnconsciousLeft, seconds);
    }

    /// <summary>
    /// The pain check for one blow of <paramref name="damage"/>: the threshold (Constitution × 0.02) and the line
    /// (Constitution × 0.01) go out as events first so modifiers can change them. Returns what it came to; when it is pain or
    /// a knockout the timers are set (the longer time wins, a knockout over pain).
    /// </summary>
    public PainResult RollPain(Entity rig, float damage, (string Bone, HitZone Zone, Vector3D<double> Point, Vector3 Direction)? hit)
    {
        float constitution = AttributesComponent.ConstitutionScoreOf(rig);
        var thresholdEvent = new PainThresholdEvent { Target = rig, Damage = damage, Threshold = constitution * PainRule.ThresholdPerConstitution };
        EventBus.Send(ref thresholdEvent);
        if (damage <= thresholdEvent.Threshold) return new PainResult(PainOutcome.None, 0f, 0f, 0f, false);
        var lineEvent = new PainLineEvent { Target = rig, Line = constitution * PainRule.LinePerConstitution };
        EventBus.Send(ref lineEvent);
        var dice = RollRules.For(rig, default, RollKind.Pain);

        ref var n = ref rig.Get<NerveComponent>();
        var random = n.Random;
        var result = PainRule.Resolve(damage, thresholdEvent.Threshold, lineEvent.Line, ref random, SeedOf(rig), dice);
        n.Random = random;
        PainRolls++;
        LastPain = result;
        var painContest = new ContestRollEvent { Kind = ContestKind.Attribute, First = rig, FirstValue = result.Roll, SecondValue = result.Line };
        EventBus.Send(ref painContest);
        if (result.Outcome == PainOutcome.InPain)
        {
            // The further over the line, the sooner the body gives out. A new blow can only hurry it.
            float fade = Math.Clamp(PainFadeSlowest - (result.Roll - result.Line), PainFadeFastest, PainFadeSlowest);
            n.PainFadeSeconds = n.InPain && n.PainFadeSeconds > 0f ? MathF.Min(n.PainFadeSeconds, fade) : fade;
            n.PainLeft = MathF.Max(n.PainLeft, result.Seconds);
        }
        else if (result.Outcome == PainOutcome.Unconscious) Knockout(ref n, result.Seconds);
        if (result.Outcome != PainOutcome.None && hit is { } h && !_body.IsDeadOrDying(rig) && h.Direction != Vector3.Zero)
            StartClutch(rig, h.Bone, h.Zone, h.Point, h.Direction, damage, result.Seconds);
        return result;
    }

    /// <summary>Drops the character into a ragdoll for at least <paramref name="seconds"/>; it gets up by itself after.</summary>
    public bool RequestRagdoll(Entity rig, float seconds)
    {
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<RagdollComponent>()) return false;
        if (!rig.Has<NerveComponent>()) AddComponent(rig, new NerveComponent());
        rig.Get<NerveComponent>().ForcedDown = MathF.Max(rig.Get<NerveComponent>().ForcedDown, seconds);
        return true;
    }

    /// <summary>Clears pain, concussion and reactions (respawn, editor reset).</summary>
    public void Restore(Entity rig)
    {
        if (!rig.Has<NerveComponent>()) return;
        ref var n = ref rig.Get<NerveComponent>();
        n.PainLeft = 0f; n.UnconsciousLeft = 0f; n.UnconsciousElapsed = 0f; n.PainWeakness = 0f; n.PainFadeSeconds = 0f; n.PendingPain = 0f; n.OxygenTimer = 0f;
        n.Daze = 0f; n.Consciousness = 1f; n.ForcedDown = 0f; n.Dazed = 0f; n.Groggy = 0f;
        n.Down = false;
        n.Clutch = ClutchHands.None; n.ClutchHold = 0f; n.ClutchWeight = 0f;
        if (rig.Has<HitReactionComponent>()) rig.Get<HitReactionComponent>().HeldDown = false;
        if (rig.Has<RagdollComponent>()) rig.Get<RagdollComponent>().Consciousness = 1f;
    }

    // =========================================================================================================
    // Pain sources
    // =========================================================================================================

    /// <summary>In pain or out cold, a body can't act.</summary>
    [Event]
    public void OnCanAct(Entity<NerveComponent> ent, ref CanActEvent ev)
    {
        if (ev.Cancelled) return;
        ref readonly var n = ref ent.Comp;
        ev.Cancelled = n.InPain || n.Unconscious;
    }

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        if (ev.Damage > 0f) _lastHit[ev.Target] = (ev.Point, ev.Direction, ev.Bone);
    }

    [Event]
    public void OnRagdollImpact(ref RagdollImpactEvent ev) => _lastHit[ev.Target] = (ev.Point, ev.Direction, ev.Bone);

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        Entity rig = ev.Target;
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<NerveComponent>() || ev.Result.BodyDamage <= 0f) return;
        (string, HitZone, Vector3D<double>, Vector3)? hit = null;
        if (_lastHit.TryGetValue(rig, out var h))
        {
            hit = (string.IsNullOrEmpty(h.Bone) ? ev.Bone : h.Bone, ev.Zone, h.Point, h.Direction);
            _lastHit.Remove(rig);
        }
        RollPain(rig, ev.Result.BodyDamage, hit);
    }

    [Event]
    public void OnOrganDamaged(ref OrganDamagedEvent ev)
    {
        if (!SkeletonHierarchy.IsAlive(ev.Owner) || !ev.Owner.Has<NerveComponent>() || !SkeletonHierarchy.IsAlive(ev.Organ)) return;
        var organ = ev.Organ.Get<OrganComponent>();
        ref var n = ref ev.Owner.Get<NerveComponent>();
        if (organ.Kind == OrganKind.Brain)
            n.Daze = MathF.Min(1.2f, n.Daze + ev.Damage / MathF.Max(1f, organ.MaxHealth) * 2.5f);
    }

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / MathF.Max(1e-4f, b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
