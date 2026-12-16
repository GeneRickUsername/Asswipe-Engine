using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Pain, consciousness and the body's reactions to them, for characters with a <see cref="NerveComponent"/>:
/// <list type="bullet">
/// <item><b>Pain</b> comes from body damage (scaled by how sensitive the hit zone is) and from damaged organs, and fades.</item>
/// <item><b>Consciousness</b> is the lowest of what pain, blood oxygen (CirculationSystem) and the brain (damage, concussion)
/// allow. It drops fast and comes back slowly, and scales the ragdoll's muscle and pose matching
/// (<see cref="RagdollComponent.Consciousness"/>).</item>
/// <item><b>Clutching</b> (NerveSystem.Clutch.cs): a painful hit makes the character hold the wound with the nearest free
/// hand, or both hands for big hits and massive pain, and hunch towards it.</item>
/// <item><b>Pain ragdoll</b>: past <see cref="NerveComponent.RagdollPain"/>, fainting, or on request
/// (<see cref="RequestRagdoll"/>), the character drops into an active ragdoll (HitReactionSystem's knockdown) and is held
/// down until the pain is below <see cref="NerveComponent.RecoverPain"/> and it is awake again; then it gets up by itself.</item>
/// <item><b>Collapse</b>: past <see cref="NerveComponent.MassivePain"/> it goes down with more muscle, curled up and
/// clutching with both hands.</item>
/// </list>
/// Runs at Main / -53, before AnimationEvaluationSystem (-50), whose Overlay and IkOverrides stages apply the clutch.
/// </summary>
public sealed partial class NerveSystem : EntitySystem
{
    [Dependency] private HitReactionSystem _reactions = default!;
    [Dependency] private BodySystem _body = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -53;

    /// <summary>Muscle of a pain ragdoll, and of a massive-pain collapse (more, so the clutch and curl show).</summary>
    public float PainRagdollMuscle { get; set; } = 0.25f;
    public float CollapseMuscle { get; set; } = 0.5f;
    /// <summary>Below this consciousness a standing character faints into a ragdoll.</summary>
    public float FaintConsciousness { get; set; } = 0.35f;
    /// <summary>A downed character needs this much consciousness to get up. Under KnockoutSystem's fading line it comes
    /// up dazed: it looks about and wanders, and can't fight, until it comes round.</summary>
    public float WakeConsciousness { get; set; } = 0.45f;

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
        float brain = _body.Function(rig, OrganKind.Brain);

        ref var n = ref rig.Get<NerveComponent>();
        n.Pain = MathF.Max(0f, n.Pain - (n.PainDecay + n.Pain * n.PainFade) * dt);
        n.Daze = MathF.Max(0f, n.Daze - dt * 0.08f);
        n.ForcedDown = MathF.Max(0f, n.ForcedDown - dt);

        float fromPain = 1f - SmoothStep(n.FaintPain, n.BlackoutPain, n.Pain);
        float fromOxygen = SmoothStep(0.2f, 0.6f, oxygen);
        float fromBrain = SmoothStep(0.15f, 0.6f, brain) * (1f - Math.Clamp(n.Daze, 0f, 1f));
        float target = dead ? 0f : MathF.Min(fromPain, MathF.Min(fromOxygen, fromBrain));
        float tau = target < n.Consciousness ? 0.25f : 2.5f;
        n.Consciousness += (target - n.Consciousness) * (1f - MathF.Exp(-dt / tau));
        if (dead) n.Consciousness = 0f;

        PressClutch(rig, ref n, dead);
        StepClutch(rig, ref n, dt, dead);

        bool massive = n.Pain >= n.MassivePain;
        bool wantDown = !dead && (n.Pain >= n.RagdollPain || n.Consciousness < FaintConsciousness || n.ForcedDown > 0f);
        // The head is ringing (KnockoutSystem's woozy stretch): it stumbles about and goes down when the stretch ends, not
        // at once from the brain's concussion or the blow's pain. Only massive pain drops it sooner.
        if (wantDown && !massive && n.ForcedDown <= 0f && rig.Has<KnockoutComponent>() && rig.Get<KnockoutComponent>().State == KnockoutState.Woozy)
            wantDown = false;
        bool holdDown = !dead && (n.Pain > n.RecoverPain || n.Consciousness < WakeConsciousness || n.ForcedDown > 0f);
        bool knockedDown = rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().KnockedDown;
        float consciousness = n.Consciousness;
        bool wasDown = n.Down;

        if (wantDown && !knockedDown && !wasDown)
        {
            n.Collapsed = massive;
            n.Down = true;
            // KnockDown may add components (storage moves): no NerveComponent ref after this call.
            if (!_reactions.KnockDown(rig, massive ? CollapseMuscle : PainRagdollMuscle))
                rig.Get<NerveComponent>().Down = false;
            knockedDown = rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().KnockedDown;
        }
        else if (knockedDown && !wasDown && holdDown)
        {
            n.Down = true; // a hit knocked it down: the pain or fainting keeps it there
        }
        else if (massive && wasDown && !n.Collapsed)
        {
            n.Collapsed = true;
        }

        ref var nerve = ref rig.Get<NerveComponent>();
        if (nerve.Down && !knockedDown)
        {
            nerve.Down = false; // got up
            nerve.Collapsed = false;
        }
        if (nerve.Collapsed && nerve.Pain < nerve.MassivePain * 0.6f) nerve.Collapsed = false;

        if (rig.Has<HitReactionComponent>())
            rig.Get<HitReactionComponent>().HeldDown = nerve.Down && holdDown;
        if (rig.Has<RagdollComponent>())
            rig.Get<RagdollComponent>().Consciousness = consciousness;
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
        n.Pain = 0f; n.Daze = 0f; n.Consciousness = 1f; n.ForcedDown = 0f; n.Dazed = 0f; n.Groggy = 0f;
        n.Down = false; n.Collapsed = false;
        n.Clutch = ClutchHands.None; n.ClutchHold = 0f; n.ClutchWeight = 0f;
        if (rig.Has<HitReactionComponent>()) rig.Get<HitReactionComponent>().HeldDown = false;
        if (rig.Has<RagdollComponent>()) rig.Get<RagdollComponent>().Consciousness = 1f;
    }

    // =========================================================================================================
    // Pain sources
    // =========================================================================================================

    /// <summary>How much a hit on each zone hurts, relative to its damage.</summary>
    public static float ZoneSensitivity(HitZone zone) => zone switch
    {
        HitZone.Head => 1.2f,
        HitZone.Neck => 1.3f,
        HitZone.Chest => 1.0f,
        HitZone.Abdomen => 1.3f,
        HitZone.Pelvis => 1.4f,
        HitZone.UpperArm or HitZone.LowerArm => 0.7f,
        HitZone.Hand or HitZone.Foot => 0.9f,
        HitZone.UpperLeg or HitZone.LowerLeg => 0.8f,
        _ => 1f
    };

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
        ref var n = ref rig.Get<NerveComponent>();
        // Constitution is pain tolerance: a tougher body feels less from the same blow.
        float pain = ev.Result.BodyDamage * n.Sensitivity * ZoneSensitivity(ev.Zone) / AttributesComponent.ConstitutionOf(rig);
        n.Pain += pain;

        if (_body.IsDeadOrDying(rig) || n.Pain < n.ClutchPain) return;
        var (point, dir, bone) = _lastHit.TryGetValue(rig, out var h) ? h : (default, Vector3.Zero, ev.Bone);
        _lastHit.Remove(rig);
        if (dir == Vector3.Zero) return;
        StartClutch(rig, string.IsNullOrEmpty(bone) ? ev.Bone : bone, ev.Zone, point, dir, ev.Result.BodyDamage, pain);
    }

    [Event]
    public void OnOrganDamaged(ref OrganDamagedEvent ev)
    {
        if (!SkeletonHierarchy.IsAlive(ev.Owner) || !ev.Owner.Has<NerveComponent>() || !SkeletonHierarchy.IsAlive(ev.Organ)) return;
        var organ = ev.Organ.Get<OrganComponent>();
        ref var n = ref ev.Owner.Get<NerveComponent>();
        n.Pain += ev.Damage * organ.PainScale / AttributesComponent.ConstitutionOf(ev.Owner);
        if (organ.Kind == OrganKind.Brain)
            n.Daze = MathF.Min(1.2f, n.Daze + ev.Damage / MathF.Max(1f, organ.MaxHealth) * 2.5f);
    }

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / MathF.Max(1e-4f, b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
