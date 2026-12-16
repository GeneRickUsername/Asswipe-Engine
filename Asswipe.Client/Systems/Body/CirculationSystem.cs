using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Blood and oxygen for characters with a <see cref="CirculationComponent"/>:
/// <list type="bullet">
/// <item>Wounds bleed by kind (<see cref="WoundKind"/>): a cut (slashing) a lot, a hole (piercing) a little, a bruise
/// (crushing) barely on the outside but into the tissue (<see cref="CirculationComponent.InternalBleeding"/>). Organs a
/// wound reaches bleed through it; organs bruised by blunt force bleed inside.</item>
/// <item>Coagulation: each bleed clots on its own, and how fast depends on how much it bleeds. A trickle clots within
/// <see cref="CirculationComponent.ClotTime"/>; a heavy bleed overwhelms clotting (<see cref="CirculationComponent.ClotCapacity"/>)
/// and slows down only as it eases; and clotting weakens as the blood (and its clotting factors) runs out.</item>
/// <item>Pressing a wound (<see cref="PressWound"/>, every frame it lasts; WoundCareSystem does it for every character out of combat): a hand on the worst wound holds back part of its
/// flow and speeds its clot. An artery only slows: while the heart beats it never clots below
/// <see cref="CirculationComponent.ArterialFloorRate"/>, pressed or not.</item>
/// <item>The heart pumps with its function (<see cref="BodySystem.Function"/>). A stopped heart bleeds less (no pressure)
/// but no oxygen reaches the brain.</item>
/// <item>Oxygen follows the pump, the lungs and the blood left. NerveSystem fades consciousness as it drops.</item>
/// <item>Death: blood below <see cref="CirculationComponent.DeathBlood"/>, or <see cref="CirculationComponent.HypoxiaDeath"/>
/// seconds with almost no oxygen.</item>
/// </list>
/// Runs at Main / -52.
/// </summary>
public sealed class CirculationSystem : EntitySystem
{
    [Dependency] private BodySystem _body = default!;
    [Dependency] private Asswipe.Shared.Systems.Body.FluidSystem _fluids = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -52;

    private readonly QueryDescription _query = new QueryDescription().WithAll<CirculationComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _frame++;
        if (deltaTime <= 0f) return;
        _scratch.Clear();
        Core.World.Query(in _query, (Entity e) => _scratch.Add(e));
        foreach (var rig in _scratch) Step(rig, deltaTime);
    }

    private void Step(Entity rig, float dt)
    {
        bool dead = rig.Has<DeadComponent>();
        float heart = dead ? 0f : _body.Function(rig, OrganKind.Heart);
        float lungs = _body.Function(rig, OrganKind.Lung);
        float pain = rig.Has<NerveComponent>() ? rig.Get<NerveComponent>().Pain : 0f;

        ref var c = ref rig.Get<CirculationComponent>();
        Init(ref c);

        // Every bleed clots on its own, by how much it bleeds; without pressure (heart stopped) it slows to a seep.
        float pressure = 0.25f + 0.75f * heart;
        // The beat: arterial bleeds push their blood out in spurts on it (the same litres on average).
        if (c.HeartRate > 1f) c.PulsePhase = (c.PulsePhase + dt * c.HeartRate / 60f) % 1f;
        float beat = MathF.Max(0f, MathF.Sin(c.PulsePhase * MathF.Tau));
        float spurt = c.HeartRate > 1f ? beat * beat * 4f : 1f; // mean 1 over a beat
        c.Pressure = heart * SmoothStep(c.DeathBlood, 1f, c.BloodFraction);
        // Clotting factors run out with the blood: full strength at full blood, half at ClotFactorBlood.
        float factors = Math.Clamp(0.5f + 0.5f * (c.BloodFraction - c.ClotFactorBlood) / MathF.Max(1e-3f, 1f - c.ClotFactorBlood), 0.1f, 1f);
        UpdatePress(rig, ref c, dt, dead);
        // An artery stays open while the heart beats: clotting brings it down to ArterialFloorRate and no further.
        float arterialFloor = Pump(heart) > 0f ? c.ArterialFloorRate : 0f;
        float lost = 0f, external = 0f;
        if (c.Bleeds != null)
        {
            for (int i = c.Bleeds.Count - 1; i >= 0; i--)
            {
                var b = c.Bleeds[i];
                b.Press = b.Id == c.PressedBleedId ? c.Press : 0f;
                // Pressing: the clot forms faster under the hand and less gets past it. An artery only slows.
                float clotBoost = 1f + b.Press * (b.Arterial ? c.PressArterialClotBoost : c.PressClotBoost);
                float flow = 1f - b.Press * (b.Arterial ? c.PressArterialFlowCut : c.PressFlowCut);
                float clot = MathF.Exp(-dt * ClotRate(c, b.Rate) * factors * clotBoost * (b.Arterial ? c.ArterialClotScale : 1f));
                if (b.Arterial)
                {
                    float floor = MathF.Min(b.Rate, arterialFloor);
                    b.Rate = floor + (b.Rate - floor) * clot;
                }
                else b.Rate *= clot;
                b.LostLastStep = b.Rate * flow * dt * pressure * (b.Arterial ? spurt : 1f);
                lost += b.LostLastStep;
                if (b.Rate < 2e-5f) { c.Bleeds.RemoveAt(i); continue; }
                external += b.Rate * flow;
            }
        }
        c.InternalBleeding *= MathF.Exp(-dt * ClotRate(c, c.InternalBleeding) * factors);
        if (c.InternalBleeding < 2e-5f) c.InternalBleeding = 0f;
        lost += c.InternalBleeding * dt * pressure;
        c.Bleeding = external + c.InternalBleeding;
        LastExternalLoss = lost - c.InternalBleeding * dt * pressure;
        c.Blood = MathF.Max(0f, c.Blood - lost);

        float bloodFraction = c.BloodFraction;
        float pump = Pump(heart);
        c.HeartRate = pump <= 0f ? 0f : (70f + pain * 0.5f + (1f - bloodFraction) * 140f) * MathF.Sqrt(pump);

        float perfusion = SmoothStep(c.DeathBlood, c.FaintBlood, bloodFraction);
        float target = MathF.Min(1f, pump * 1.15f) * (0.35f + 0.65f * lungs) * perfusion;
        float tau = target < c.Oxygen ? 3f : 2f;
        c.Oxygen += (target - c.Oxygen) * (1f - MathF.Exp(-dt / tau));

        c.Hypoxia = c.Oxygen < 0.12f ? c.Hypoxia + dt : MathF.Max(0f, c.Hypoxia - dt * 2f);
        if (dead) return;
        if (bloodFraction <= c.DeathBlood) _body.RequestDeath(rig, "blood loss");
        else if (c.Hypoxia >= c.HypoxiaDeath) _body.RequestDeath(rig, pump <= 0f ? "heart stopped" : "no oxygen");
    }

    private static float Pump(float heart) => heart <= 0.05f ? 0f : heart;

    /// <summary>
    /// Has <paramref name="rig"/> press its worst wound this frame, as hard as <paramref name="strength"/> (0..1). Call it
    /// every frame the press should last (player input, AI); it lets go when the calls stop. A pressed wound bleeds less
    /// and clots faster; an arterial one only slows, it never closes under the hand.
    /// </summary>
    public static void PressWound(Entity rig, float strength = 1f)
    {
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<CirculationComponent>() || !CanPressWound(rig)) return;
        ref var c = ref rig.Get<CirculationComponent>();
        c.PressWanted = MathF.Max(c.PressWanted, Math.Clamp(strength, 0f, 1f));
    }

    /// <summary>Below this consciousness a character can't hold pressure on a wound (it is too far gone).</summary>
    public static float PressMinConsciousness { get; set; } = 0.5f;
    /// <summary>Share of the nerves' ragdoll pain at and over which the pain is too much to press a wound (the hands
    /// still grab it, they don't hold it shut).</summary>
    public static float PressMaxPainShare { get; set; } = 0.75f;
    /// <summary>Concussion (NerveComponent.Daze) and dazed share (NerveComponent.Dazed) at which it can't press either.</summary>
    public static float PressMaxConcussion { get; set; } = 0.25f;
    public static float PressMaxDazed { get; set; } = 0.5f;

    /// <summary>
    /// Whether <paramref name="rig"/> can press on its wounds to slow the bleeding: alive, conscious enough, not dazed (a
    /// knockout, concussion, coming round) and not in too much pain. No key, brain or clutch presses a wound otherwise.
    /// </summary>
    public static bool CanPressWound(Entity rig) => WhyCantPress(rig) == null;

    /// <summary>Why <paramref name="rig"/> can't press its wounds now ("unconscious", "dazed", "in too much pain",
    /// "dead"), or null when it can.</summary>
    public static string? WhyCantPress(Entity rig)
    {
        if (!SkeletonHierarchy.IsAlive(rig) || rig.Has<DeadComponent>()) return "dead";
        if (rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>() is { Dead: true } or { Dying: true }) return "dead";
        if (rig.Has<KnockoutComponent>() && rig.Get<KnockoutComponent>().State != KnockoutState.None)
            return rig.Get<KnockoutComponent>().State is KnockoutState.Out or KnockoutState.Falling ? "unconscious" : "dazed";
        if (rig.Has<NerveComponent>())
        {
            ref readonly var n = ref rig.Get<NerveComponent>();
            if (n.Consciousness < PressMinConsciousness) return "unconscious";
            if (n.Daze >= PressMaxConcussion || n.Dazed >= PressMaxDazed) return "dazed";
            if (n.Pain >= n.RagdollPain * PressMaxPainShare) return "in too much pain";
        }
        return null;
    }

    /// <summary>The wound a hand would go to: the one losing the most blood (arteries first, they lose the most).</summary>
    public static Bleed? WorstBleed(in CirculationComponent c, string? bone = null)
    {
        Bleed? worst = null;
        float best = 0f;
        if (c.Bleeds == null) return null;
        foreach (var b in c.Bleeds)
        {
            if (bone != null && b.Bone != bone) continue;
            float score = b.Rate * (b.Arterial ? 4f : 1f);
            if (score > best) { best = score; worst = b; }
        }
        return worst;
    }

    /// <summary>
    /// The worst wound <paramref name="rig"/> has a hand for (WoundReach: an arm cannot hold a wound on itself, and an arm
    /// too hurt to work holds nothing). Null when there is none: those wounds bleed on unheld.
    /// </summary>
    public static Bleed? WorstPressable(Entity rig, in CirculationComponent c, string? bone = null)
    {
        Bleed? worst = null;
        float best = 0f;
        if (c.Bleeds == null) return null;
        foreach (var b in c.Bleeds)
        {
            if (bone != null && b.Bone != bone) continue;
            float score = b.Rate * (b.Arterial ? 4f : 1f);
            if (score > best && WoundReach.PressOf(rig, b.Bone) > 0f) { best = score; worst = b; }
        }
        return worst;
    }

    /// <summary>
    /// Ramps the press toward what was asked this frame and keeps the hand on one wound while it presses. Unasked, a
    /// hand clutching a bleeding wound from pain (NerveComponent.Clutch) presses it too, a little less hard.
    /// </summary>
    private static void UpdatePress(Entity rig, ref CirculationComponent c, float dt, bool dead)
    {
        float want = dead ? 0f : c.PressWanted;
        c.PressWanted = 0f;
        Bleed? held = Find(c, c.PressedBleedId);
        if (want > 0f)
        {
            // A new press goes to the worst wound; an ongoing one stays where the hand is (unless that wound has closed).
            if (held == null || c.Press <= 0f)
            {
                var worst = WorstPressable(rig, c);
                if (worst != null && worst != held) { held = worst; c.Press = 0f; }
            }
        }
        else if (!dead && rig.Has<NerveComponent>() && CanPressWound(rig))
        {
            var n = rig.Get<NerveComponent>();
            if (n.Clutch != ClutchHands.None && n.ClutchWeight > 0.3f && !string.IsNullOrEmpty(n.ClutchBone))
            {
                var onBone = held != null && held.Bone == n.ClutchBone ? held : WorstPressable(rig, c, n.ClutchBone);
                if (onBone != null)
                {
                    if (onBone != held) { held = onBone; c.Press = 0f; }
                    want = n.ClutchWeight * c.ClutchPress;
                }
            }
        }
        // Only as hard as the hands that can hold it: none for a wound on the only working arm (it bleeds on), one hand
        // of two on the trunk or a leg presses less.
        if (held != null) want *= WoundReach.PressOf(rig, held.Bone);
        float step = dt / MathF.Max(1e-3f, c.PressRampTime);
        c.Press = held == null ? 0f : c.Press + Math.Clamp(want - c.Press, -step, step);
        c.PressedBleedId = held != null && c.Press > 0f ? held.Id : -1;
    }

    private static Bleed? Find(in CirculationComponent c, int id)
    {
        if (c.Bleeds == null || id < 0) return null;
        foreach (var b in c.Bleeds) if (b.Id == id) return b;
        return null;
    }

    /// <summary>Litres lost through open wounds in the last step of the last character stepped (tests).</summary>
    public float LastExternalLoss { get; private set; }

    /// <summary>
    /// Clotting rate (1/s) of a bleed of <paramref name="rate"/> litres/s: 1.1 / ClotTime for a trickle (down to a third in
    /// ClotTime), slower the more it bleeds, so a gash outlasts a scratch.
    /// </summary>
    public static float ClotRate(in CirculationComponent c, float rate) =>
        1.1f / MathF.Max(1f, c.ClotTime) / (1f + rate / MathF.Max(1e-5f, c.ClotCapacity));

    private static void Init(ref CirculationComponent c)
    {
        if (c.Initialized) return;
        c.Blood = c.MaxBlood;
        c.Oxygen = 1f;
        c.Initialized = true;
    }

    /// <summary>
    /// A hit that reached the body opens a wound that bleeds by its kind (a guard that took it leaves none). Its organs
    /// come in through <see cref="OnOrganDamaged"/> during the DamageDealtEvent that follows.
    /// </summary>
    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        _lastBleed = null;
        if (ev.Damage <= 0f || (ev.Flags & HitFlags.Blocked) != 0 || !SkeletonHierarchy.IsAlive(ev.Target) || !ev.Target.Has<CirculationComponent>()) return;
        ref var c = ref ev.Target.Get<CirculationComponent>();
        Init(ref c);
        float damage = (ev.Flags & HitFlags.Glancing) != 0 ? ev.Damage * 0.5f : ev.Damage;
        float rate = ev.Wound switch
        {
            WoundKind.Slashing => damage * c.BleedPerDamage * c.SlashBleedScale,
            WoundKind.Piercing => damage * c.BleedPerDamage * c.PierceBleedScale,
            _ => damage * c.BluntBleedPerDamage
        };
        if (rate <= 0f) return;
        var bleed = new Bleed
        {
            Id = c.NextBleedId++,
            Kind = ev.Wound,
            Rate = rate,
            Bone = ev.Bone,
            Point = ev.Point,
            Direction = ev.Direction,
            CutAxis = ev.Wound == WoundKind.Slashing ? ev.CutAxis : Vector3.Zero,
            CutLength = ev.Wound == WoundKind.Slashing ? CutLength(damage) : 0f,
            Arterial = WoundRules.IsOpen(ev.Wound) && (damage >= c.ArterialDamage || rate >= c.ArterialRate),
        };
        AddBleed(ref c, bleed);
        _lastBleed = (ev.Target, bleed, _frame);
    }

    /// <summary>How long a cut of <paramref name="damage"/> is along the skin (m).</summary>
    public static float CutLength(float damage) => Math.Clamp(0.04f + damage * 0.004f, 0.04f, 0.24f);

    private static void AddBleed(ref CirculationComponent c, Bleed bleed)
    {
        c.Bleeds ??= new List<Bleed>();
        c.Bleeds.Add(bleed);
        c.Bleeding += bleed.Rate;
        if (c.Bleeds.Count <= CirculationComponent.MaxBleeds) return;
        // Too many: the smallest merges into the next smallest (the wound shown for it is the bigger one).
        c.Bleeds.Sort((a, b) => a.Rate.CompareTo(b.Rate));
        c.Bleeds[1].Rate += c.Bleeds[0].Rate;
        c.Bleeds.RemoveAt(0);
    }

    /// <summary>The wound the hit being resolved opened, so organs it reaches bleed through it.</summary>
    private (Entity Target, Bleed Bleed, int Frame)? _lastBleed;
    private int _frame;

    /// <summary>Crushing hits (and falls) bleed into the tissue: a bruise.</summary>
    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        if (!SkeletonHierarchy.IsAlive(ev.Target) || !ev.Target.Has<CirculationComponent>() || ev.Result.BodyDamage <= 0f) return;
        if (ev.Result.Wound != WoundKind.Crushing) return;
        ref var c = ref ev.Target.Get<CirculationComponent>();
        Init(ref c);
        float add = ev.Result.BodyDamage * c.BruiseInternalBleedPerDamage * c.InternalBleedScale;
        c.InternalBleeding += add;
        c.Bleeding += add;
    }

    /// <summary>
    /// A damaged organ bleeds: out through the wound that reached it (a stab to the liver pours), or inside when blunt
    /// force (or an organ hit without a wound) did it.
    /// </summary>
    [Event]
    public void OnOrganDamaged(ref OrganDamagedEvent ev)
    {
        if (!SkeletonHierarchy.IsAlive(ev.Owner) || !ev.Owner.Has<CirculationComponent>() || !SkeletonHierarchy.IsAlive(ev.Organ)) return;
        ref var c = ref ev.Owner.Get<CirculationComponent>();
        Init(ref c);
        float add = ev.Damage * ev.Organ.Get<OrganComponent>().BleedScale;
        if (_lastBleed is { } last && last.Target == ev.Owner && last.Frame == _frame && WoundRules.IsOpen(last.Bleed.Kind) && c.Bleeds != null && c.Bleeds.Contains(last.Bleed))
        {
            last.Bleed.Rate += add;
            if (last.Bleed.Rate >= c.ArterialRate) last.Bleed.Arterial = true; // it reached a vessel-rich organ
        }
        else
        {
            add *= c.InternalBleedScale;
            c.InternalBleeding += add;
        }
        c.Bleeding += add;
    }

    /// <summary>Refills the blood and stops the bleeding (respawn, editor reset); the body's fluids go back to how they started.</summary>
    public void Restore(Entity rig)
    {
        _fluids.Restore(rig);
        if (!rig.Has<CirculationComponent>()) return;
        ref var c = ref rig.Get<CirculationComponent>();
        c.Blood = c.MaxBlood;
        c.Bleeding = 0f;
        c.InternalBleeding = 0f;
        c.Bleeds?.Clear();
        c.Press = 0f;
        c.PressWanted = 0f;
        c.PressedBleedId = -1;
        c.Oxygen = 1f;
        c.Hypoxia = 0f;
        c.Initialized = true;
    }

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / MathF.Max(1e-4f, b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
