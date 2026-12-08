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
/// <item>Wounds bleed: penetrating damage (and damaged organs) add bleeding that clots over
/// <see cref="CirculationComponent.ClotTime"/>; blunt damage bleeds a little.</item>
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

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -52;

    private readonly QueryDescription _query = new QueryDescription().WithAll<CirculationComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        _scratch.Clear();
        Core.World.Query(in _query, (Entity e) => _scratch.Add(e));
        foreach (var rig in _scratch) Step(rig, deltaTime);
    }

    private void Step(Entity rig, float dt)
    {
        bool dead = rig.Has<HealthComponent>() && rig.Get<HealthComponent>().Dead;
        float heart = dead ? 0f : _body.Function(rig, OrganKind.Heart);
        float lungs = _body.Function(rig, OrganKind.Lung);
        float pain = rig.Has<NerveComponent>() ? rig.Get<NerveComponent>().Pain : 0f;

        ref var c = ref rig.Get<CirculationComponent>();
        Init(ref c);

        // Bleeding clots towards nothing; without pressure (heart stopped) it slows to a seep.
        c.Bleeding *= MathF.Exp(-dt * 1.1f / MathF.Max(1f, c.ClotTime));
        c.Blood = MathF.Max(0f, c.Blood - c.Bleeding * dt * (0.25f + 0.75f * heart));

        float bloodFraction = c.BloodFraction;
        float pump = heart <= 0.05f ? 0f : heart;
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

    private static void Init(ref CirculationComponent c)
    {
        if (c.Initialized) return;
        c.Blood = c.MaxBlood;
        c.Oxygen = 1f;
        c.Initialized = true;
    }

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        if (!SkeletonHierarchy.IsAlive(ev.Target) || !ev.Target.Has<CirculationComponent>() || ev.Result.BodyDamage <= 0f) return;
        ref var c = ref ev.Target.Get<CirculationComponent>();
        Init(ref c);
        bool open = ev.Type is DamageType.Ballistic or DamageType.Arrow or DamageType.Blade or DamageType.Throwable &&
                    ev.Result.Outcome is PenetrationOutcome.Full or PenetrationOutcome.Partial or PenetrationOutcome.Unarmored;
        c.Bleeding += ev.Result.BodyDamage * (open ? c.BleedPerDamage : c.BluntBleedPerDamage);
    }

    [Event]
    public void OnOrganDamaged(ref OrganDamagedEvent ev)
    {
        if (!SkeletonHierarchy.IsAlive(ev.Owner) || !ev.Owner.Has<CirculationComponent>() || !SkeletonHierarchy.IsAlive(ev.Organ)) return;
        ref var c = ref ev.Owner.Get<CirculationComponent>();
        Init(ref c);
        c.Bleeding += ev.Damage * ev.Organ.Get<OrganComponent>().BleedScale;
    }

    /// <summary>Refills the blood and stops the bleeding (respawn, editor reset).</summary>
    public void Restore(Entity rig)
    {
        if (!rig.Has<CirculationComponent>()) return;
        ref var c = ref rig.Get<CirculationComponent>();
        c.Blood = c.MaxBlood;
        c.Bleeding = 0f;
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
