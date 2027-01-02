using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Items;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Systems.Movement;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Keeps each character's <see cref="LimbConditionComponent"/>: how hurt a limb is comes from its
/// wounds (WoundSystem). Characters that fight
/// (they have a <see cref="NerveComponent"/> and move) get the component on their first limb hit. What the condition does is
/// read elsewhere: BalanceSystem (limp, buckle, sag, collapse, step reach), CombatActionSystem (strike and guard power per
/// arm), RagdollSystem (muscle per body).
/// Limbs also run on the blood's oxygen: they draw it straight from the bloodstream (<see cref="CirculationComponent.LimbDraw"/>,
/// organs first) for what they do (an attack takes <see cref="LimbConditionComponent.AttackOxygen"/>, guarding and moving a
/// steady draw by how hard), and what the blood has left is their <see cref="LimbConditionComponent.Availability"/>:
/// thin blood, tired limbs. Spam attacks and the oxygen drains linearly with them until the body is winded.
/// Runs at Main / -60 (its effects are read next frame).
/// </summary>
public sealed class LimbConditionSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    [Dependency] private LimbSystem _limbs = default!;

    private readonly QueryDescription _query = new QueryDescription().WithAll<LimbConditionComponent>();
    private readonly QueryDescription _fighters = new QueryDescription()
        .WithAll<NerveComponent, CombatMovementComponent, CirculationComponent>().WithNone<LimbConditionComponent>();
    private readonly List<Entity> _newFighters = new();

    /// <summary>Where the blood's oxygen is when the limbs are fully available again (above the organs' reserve).</summary>
    public float FullAvailabilityOxygen { get; set; } = 0.8f;
    private readonly List<Entity> _scratch = new();

    /// <summary>Last limb damage taken (tests): who, which limb, how much.</summary>
    public (Entity Target, Limb Limb, float Damage)? LastLimbHit { get; private set; }

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        Entity rig = ev.Target;
        if (!SkeletonHierarchy.IsAlive(rig) || ev.Result.BodyDamage <= 0f) return;
        if (LimbConditionComponent.LimbOf(ev.Bone ?? string.Empty, ev.Zone) is not { } limb) return;
        if (!rig.Has<LimbConditionComponent>())
        {
            if (!rig.Has<NerveComponent>() || !rig.Has<CombatMovementComponent>()) return;
            AddComponent(rig, new LimbConditionComponent());
            WoundWork.Sync(rig);
        }
        LastLimbHit = (rig, limb, ev.Result.BodyDamage);
    }

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        // Everyone who fights has limbs that run on oxygen, not only those who have been hit.
        _newFighters.Clear();
        Core.World.Query(in _fighters, (Entity e) => _newFighters.Add(e));
        foreach (var e in _newFighters) AddComponent(e, new LimbConditionComponent());
        _scratch.Clear();
        Core.World.Query(in _query, (Entity e) => _scratch.Add(e));
        foreach (var rig in _scratch)
        {
            ref var c = ref rig.Get<LimbConditionComponent>();
            UseOxygen(rig, ref c, deltaTime);

            UpdateStrength(rig, ref c, deltaTime);
        }
    }

    private void UpdateStrength(Entity rig, ref LimbConditionComponent c, float dt)
    {
        if (rig.Has<DeadComponent>()) { c.MotorGain = 0f; return; }
        float deficit = 0f;
        if (rig.Has<CirculationComponent>() && rig.Get<CirculationComponent>() is { Initialized: true } blood)
        {
            // Blood loss can weaken the limbs before saturation falls. Avoid counting the same deficit twice.
            float volume = SmoothStep(blood.NoPerfusionBlood, 0.95f, blood.BloodFraction);
            float oxygen = SmoothStep(CirculationSystem.LimbReserve, FullAvailabilityOxygen, blood.Oxygen);
            deficit = 1f - MathF.Min(volume, oxygen);
        }
        float tau = deficit > c.Weakness ? c.FatigueSeconds : c.RecoverySeconds;
        c.Weakness += (deficit - c.Weakness) * (1f - MathF.Exp(-dt / MathF.Max(0.05f, tau)));
        if (c.Weakness < 0.001f && deficit == 0f) c.Weakness = 0f;
        c.MotorGain = 1f - 0.94f * c.Weakness;
        c.SwayPhase = c.Weakness > 0f ? (c.SwayPhase + dt * (2.8f - c.Weakness)) % (20f * MathF.PI) : 0f;
    }

    /// <summary>
    /// The limbs' oxygen this frame: charges what the powered actions take from the blood (linear: more attacks, more oxygen),
    /// then sets how much of it the limbs can have (<see cref="LimbConditionComponent.Availability"/>).
    /// </summary>
    private void UseOxygen(Entity rig, ref LimbConditionComponent c, float dt)
    {
        if (!rig.Has<CirculationComponent>()) { c.Availability = 1f; return; }
        ref var blood = ref rig.Get<CirculationComponent>();
        if (!blood.Initialized || rig.Has<DeadComponent>()) { c.Availability = 1f; return; }

        float draw = 0f;
        if (rig.Has<CombatActionComponent>())
        {
            var a = rig.Get<CombatActionComponent>();
            byte now = (byte)a.State;
            // An attack is charged as it starts, by how heavy it is and the fighter's style familiarity cost.
            if (a.State == CombatActionState.Windup && c.PrevAction != now)
            {
                float styleMult = rig.Has<CombatStyleComponent>() ? MathF.Max(0.5f, rig.Get<CombatStyleComponent>().ActiveCost.StaminaMult) : 1f;
                Spend(rig, c.AttackOxygen * (a.HeavyAttack ? 1.8f : 1f) * styleMult);
            }
            c.PrevAction = now;
            if (a.Blocking) draw += c.GuardOxygen;
            if (a.ClinchWith != Entity.Null) draw += c.GuardOxygen * 1.6f;
        }
        if (rig.Has<BindComponent>() && rig.Get<BindComponent>().Bound)
            draw += c.GuardOxygen * 1.4f;
        // In deep water the sea carries it, so its speed says nothing.
        if (rig.Has<SwimmingComponent>() && rig.Has<CombatMovementComponent>() && rig.Get<CombatMovementComponent>().Mode == MovementMode.Swim)
            draw += c.WalkOxygen * rig.Get<SwimmingComponent>().Effort;
        else if (rig.Has<CombatMovementComponent>())
        {
            var m = rig.Get<CombatMovementComponent>();
            float speed = Upright.Level(m.Velocity, CombatMovementSystem.UpOf(rig)).Length();
            float walk = MathF.Max(0.1f, m.WalkSpeed), run = MathF.Max(walk + 0.1f, m.RunSpeed);
            draw += c.WalkOxygen * Math.Clamp(speed / walk, 0f, 1f) + c.SprintOxygen * Math.Clamp((speed - walk) / (run - walk), 0f, 1f);
            // One leg hopping, or the arms alone, does the work of two legs. A crutch takes part of a hop.
            if (rig.Has<LostLegsComponent>() && rig.Get<LostLegsComponent>() is var legs && MathF.Max(legs.Hop * (1f - CrutchComponent.Help(rig)), legs.Crawl) is var lost and > 0f)
                draw += c.WalkOxygen * (MathF.Max(1f, c.HopEffort) - 1f) * lost * Math.Clamp(speed / (walk * 0.5f), 0f, 1f);
        }
        blood.LimbDraw += draw;
        if (rig.Has<BreathingComponent>()) rig.Get<BreathingComponent>().Effort += draw * dt;

        // What the blood has over the organs' reserve is what the limbs can have.
        float reserve = CirculationSystem.LimbReserve;
        float t = Math.Clamp((blood.Oxygen - reserve) / MathF.Max(0.05f, FullAvailabilityOxygen - reserve), 0f, 1f);
        c.Availability = MathF.Max(Math.Clamp(c.MinAvailability, 0f, 1f), t * t * (3f - 2f * t));
    }

    /// <summary>
    /// Takes <paramref name="oxygen"/> (blood saturation) out of the blood for something the limbs just did (an attack):
    /// linear in what was done, and never under the organs' reserve (<see cref="CirculationSystem.LimbReserve"/>).
    /// </summary>
    public static void Spend(Entity rig, float oxygen)
    {
        if (oxygen <= 0f || !SkeletonHierarchy.IsAlive(rig) || !rig.Has<CirculationComponent>()) return;
        ref var blood = ref rig.Get<CirculationComponent>();
        blood.Saturation = MathF.Max(MathF.Min(blood.Saturation, CirculationSystem.LimbReserve), blood.Saturation - oxygen);
        if (rig.Has<BreathingComponent>()) rig.Get<BreathingComponent>().Effort += oxygen;
    }

    /// <summary>Heals every limb (respawn, editor reset).</summary>
    public void Restore(Entity rig)
    {
        if (!rig.IsAlive() || !rig.Has<LimbConditionComponent>()) return;
        WoundWork.Clear(rig);
        _limbs.Restore(rig);
        ref var c = ref rig.Get<LimbConditionComponent>();
        c.ArmL = c.ArmR = c.LegL = c.LegR = 0f;
        c.BuckleL = c.BuckleR = 0f;
        c.Weakness = c.SwayPhase = 0f;
        c.MotorGain = 1f;
        c.Availability = 1f;
        c.PrevAction = 0;
    }

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / MathF.Max(1e-4f, b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
