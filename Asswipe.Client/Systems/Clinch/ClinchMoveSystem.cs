using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Systems.Physics;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The moves of a weapon's graph that work in a clinch (<see cref="MoveKind"/>). A grip takes hold with its hand, a shove
/// breaks every grip and pushes both apart, a trip or pull pushes the other's centre of mass across its stance, where the feet
/// hold it worst, and a sweep at the legs hobbles its steps: BalanceSystem then stumbles it or takes it down.
/// </summary>
public sealed class ClinchMoveSystem : EntitySystem
{
    [Dependency] private BalanceSystem _balance = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private ClinchSystem _clinch = default!;
    [Dependency] private GripSystem _grips = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -67; // after the clinch, before its grips are stepped

    private static readonly QueryDescription Fighters = new QueryDescription().WithAll<ClinchComponent, CombatActionComponent, CombatMovementComponent, TransformComponent>();
    private readonly List<Entity> _fighters = new();
    private readonly List<(Leg Leg, Vector3 At)> _feet = new();
    private readonly Dictionary<Entity, (int Combo, int Chain)> _fired = new();
    private readonly Dictionary<Entity, float> _directCooldown = new();
    private readonly List<Entity> _expiredCd = new();

    /// <summary>Last shove or trip (tests, debug).</summary>
    public (Entity From, Entity To, MoveKind Kind, Vector3 Push)? LastMoveEffect { get; private set; }

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f || !_clinch.Enabled) return;
        float dt = MathF.Min(deltaTime, 0.05f);
        _expiredCd.Clear();
        foreach (var k in _directCooldown.Keys) _expiredCd.Add(k);
        for (int i = 0; i < _expiredCd.Count; i++)
        {
            var k = _expiredCd[i];
            if ((_directCooldown[k] -= dt) <= 0f) _directCooldown.Remove(k);
        }

        _fighters.Clear();
        Core.World.Query(in Fighters, (Entity e) => _fighters.Add(e));
        foreach (var e in _fighters)
        {
            ref var a = ref e.Get<CombatActionComponent>();
            if (a.ClinchWith != Entity.Null && a.State == CombatActionState.Idle && !_directCooldown.ContainsKey(e))
            {
                if (TryDirectClinchMove(e, ref a, a.ClinchWith)) continue;
            }
            if (a.State != CombatActionState.Active) { _fired.Remove(e); continue; }
            var atk = CombatRules.CurrentAttack(_weaponry.CurrentWeapon(e), a);
            if (atk == null || atk.Kind == MoveKind.Strike) continue;
            // A reaching grip takes once the hand gets to the socket (any time in the strike's window).
            if (atk.Kind == MoveKind.Grip) { Grip(e, a.ClinchWith, atk); continue; }
            var key = (a.ComboIndex, a.ChainCount);
            if (_fired.TryGetValue(e, out var f) && f == key) continue;
            _fired[e] = key;
            if (atk.Kind == MoveKind.Shove) Shove(e, a.ClinchWith, atk);
            else if (atk.Kind == MoveKind.Trip) Trip(e, a.ClinchWith, atk);
        }
    }

    /// <summary>
    /// Direct directional grapple/clinch maneuvers available whenever locked in a clinch:
    /// Throw (T): Weapon Strip / Disarm if holding their weapon wrist;
    /// Back + LMB: Shove apart;
    /// Duck/C + LMB: Foot Sweep / Trip;
    /// Left/Right + LMB or Heavy: Hip Toss / Throw (opposed Grapple roll -> ragdoll toss);
    /// Forward + LMB: Close-range Knee/Elbow body jolt.
    /// </summary>
    private bool TryDirectClinchMove(Entity e, ref CombatActionComponent a, Entity o)
    {
        if (!CloseQuarters.Able(e) || !CloseQuarters.Able(o)) return false;
        bool holding = _grips.GripsOf(e).Any(g => g.Held == o);

        // 1. Disarm / Weapon Strip (T while holding opponent's weapon wrist)
        if (a.Intent.Throw && holding)
        {
            a.Intent.Throw = false;
            Entity weapon = new WeaponView(o).Held;
            if (weapon != Entity.Null && SkeletonHierarchy.IsAlive(weapon))
            {
                _directCooldown[e] = 0.85f;
                TriggerClinchAnim(e, CombatTechniqueKind.WeaponStripDisarm, 0.55f);
                int margin = CloseQuarters.Contest(e, o, Asswipe.Shared.Combat.RollKind.Grapple,
                    _weaponry.ModifiersOf(e).AttackRoll + Asswipe.Shared.Combat.AbilityContest.ModifierOf(e, Ability.Strength),
                    _weaponry.ModifiersOf(o).DefenseRoll + Asswipe.Shared.Combat.AbilityContest.ModifierOf(o, Ability.Strength));
                if (margin > 0 && _hands.LetGo(o, weapon))
                {
                    if (!weapon.Has<FloorItemComponent>()) AddComponent(weapon, new FloorItemComponent());
                    LastMoveEffect = (e, o, MoveKind.Grip, CloseQuarters.Across(e, o));
                }
                return true;
            }
        }

        if (!a.Intent.Attack && !a.Intent.Heavy) return false;

        // 2. Back + LMB -> Shove
        if (a.Intent.Direction == MoveDirection.Back)
        {
            a.Intent.Attack = a.Intent.Heavy = false;
            _directCooldown[e] = 0.8f;
            TriggerClinchAnim(e, CombatTechniqueKind.ClinchShove, 0.48f);
            Shove(e, o, new AttackDefinition { BalancePush = 2.8f });
            return true;
        }

        // 3. Crouch/Duck + LMB -> Foot Sweep / Trip (De-Ashi-Barai)
        if (a.Intent.Duck)
        {
            a.Intent.Attack = a.Intent.Heavy = false;
            _directCooldown[e] = 0.75f;
            TriggerClinchAnim(e, CombatTechniqueKind.FootSweepDeAshi, 0.56f);
            Trip(e, o, new AttackDefinition { Limb = AttackLimb.FootR, BalancePush = 2.6f });
            return true;
        }

        // 4. Left / Right + LMB (or Heavy) while holding a grip -> Hip Toss / Judo O-Goshi Throw
        if (holding && (a.Intent.Heavy || a.Intent.Direction is MoveDirection.Left or MoveDirection.Right))
        {
            a.Intent.Attack = a.Intent.Heavy = false;
            _directCooldown[e] = 1.1f;
            TriggerClinchAnim(e, CombatTechniqueKind.HipThrowOGoshi, 0.68f);
            int margin = CloseQuarters.Contest(e, o, Asswipe.Shared.Combat.RollKind.Grapple,
                _weaponry.ModifiersOf(e).AttackRoll + Asswipe.Shared.Combat.AbilityContest.ModifierOf(e, Ability.Strength),
                _weaponry.ModifiersOf(o).DefenseRoll + Math.Max(
                    Asswipe.Shared.Combat.AbilityContest.ModifierOf(o, Ability.Strength),
                    Asswipe.Shared.Combat.AbilityContest.ModifierOf(o, Ability.Agility)));
            if (margin > 0)
            {
                _grips.Break(e, o);
                Vector3 up = CloseQuarters.Up(o);
                Vector3 across = CloseQuarters.Across(e, o);
                Vector3 side = Vector3.Normalize(Vector3.Cross(up, across)) * (a.Intent.Direction == MoveDirection.Left ? -1f : 1f);
                Vector3 throwVel = (across * 2.4f + side * 2.2f + up * 2.6f);
                _ragdolls.EnterActive(o, 0.25f);
                _ragdolls.QueueVelocity(o, throwVel, Vector3.Cross(up, Vector3.Normalize(throwVel)) * 5f);
                LastMoveEffect = (e, o, MoveKind.Trip, throwVel);
            }
            else
            {
                _balance.Push(e, -CloseQuarters.Across(e, o) * 1.4f);
            }
            return true;
        }

        // 5. Forward + LMB -> Close-range Thai Plum Clinch Knee
        if (a.Intent.Direction == MoveDirection.Forward && holding)
        {
            a.Intent.Attack = a.Intent.Heavy = false;
            _directCooldown[e] = 0.65f;
            TriggerClinchAnim(e, CombatTechniqueKind.ClinchKnee, 0.48f);
            Vector3 dir = CloseQuarters.Across(e, o);
            float power = 2.2f * CloseQuarters.Strength(e, Limb.LegL, Limb.LegR) / MathF.Max(0.4f, CloseQuarters.Strength(o, Limb.LegL, Limb.LegR));
            _balance.Push(o, dir * power);
            if (o.Has<NerveComponent>())
                o.Get<NerveComponent>().PendingPain += 16f;
            LastMoveEffect = (e, o, MoveKind.Strike, dir * power);
            return true;
        }

        return false;
    }

    private void TriggerClinchAnim(Entity e, CombatTechniqueKind kind, float duration)
    {
        if (!e.Has<CombatStyleComponent>()) AddComponent(e, new CombatStyleComponent());
        ref var style = ref e.Get<CombatStyleComponent>();
        style.ClinchMove = kind;
        style.ClinchMoveTime = 0f;
        style.ClinchMoveDuration = duration;
    }

    private void Grip(Entity e, Entity o, AttackDefinition atk)
    {
        if (o == Entity.Null || !o.Has<ClinchComponent>() || o.Get<ClinchComponent>().Socket(atk.Socket) is not { } socket) return;
        bool left = CombatRules.LeftLimb(CombatRules.PhysicalLimb(e, atk.Limb));
        foreach (var hand in HandsSystem.All(e))
            if (HandsSystem.Free(hand) && hand.Get<HandComponent>().Left == left && _clinch.InReach(e, hand, o, socket)) _grips.Take(e, hand, o, socket);
    }

    private void Shove(Entity e, Entity o, AttackDefinition atk)
    {
        if (o == Entity.Null) return;
        _grips.Break(e, o);
        Vector3 dir = CloseQuarters.Across(e, o);
        float power = MathF.Max(0.5f, atk.BalancePush) * CloseQuarters.Strength(e, Limb.ArmL, Limb.ArmR) / MathF.Max(0.3f, CloseQuarters.Strength(o, Limb.LegL, Limb.LegR));
        _balance.Push(o, dir * power);
        _balance.Push(e, -dir * (power * 0.35f));
        float cd = e.Get<ClinchComponent>().ShoveCooldown;
        _clinch.Rest(e, cd);
        _clinch.Rest(o, cd);
        LastMoveEffect = (e, o, MoveKind.Shove, dir * power);
    }

    private void Trip(Entity e, Entity o, AttackDefinition atk)
    {
        if (o == Entity.Null) return;
        bool sweep = atk.Limb is AttackLimb.FootL or AttackLimb.FootR;
        bool held = _grips.GripsOf(e).Any(g => g.Held == o);
        if (!sweep && !held) return; // a pull needs something to pull with
        Vector3 up = CloseQuarters.Up(o);
        // Across the stance: perpendicular to the line between its feet, where the base is narrowest; toward the puller
        // (a pull) or the way the sweeping foot goes (a sweep: across the line between them).
        Vector3 across = Vector3.UnitX;
        Vector3 toward = -CloseQuarters.Across(e, o);
        if (_balance.TryMeasure(o, up, _feet, out _, out _))
        {
            // On one foot it is as narrow every way.
            Vector3 widest = Vector3.Zero;
            foreach (var (_, a) in _feet)
                foreach (var (_, b) in _feet)
                {
                    Vector3 feet = b - a; feet -= up * Vector3.Dot(feet, up);
                    if (feet.LengthSquared() > widest.LengthSquared()) widest = feet;
                }
            across = widest.LengthSquared() > 1e-6f ? Vector3.Normalize(Vector3.Cross(up, widest)) : toward;
        }
        Vector3 sweepDir = Vector3.Normalize(Vector3.Cross(up, CloseQuarters.Across(e, o))) * (CombatRules.LeftLimb(CombatRules.PhysicalLimb(e, atk.Limb)) ? -1f : 1f);
        Vector3 want = sweep ? sweepDir : toward;
        if (Vector3.Dot(across, want) < 0f) across = -across;
        Vector3 dir = Vector3.Normalize(across * 0.7f + want * 0.3f);
        float power = MathF.Max(0.5f, atk.BalancePush) * CloseQuarters.Strength(e, Limb.ArmL, Limb.ArmR) / MathF.Max(0.3f, CloseQuarters.Strength(o, Limb.LegL, Limb.LegR));
        _balance.Push(o, dir * power);
        if (sweep) _balance.Hobble(o, 0.45f);
        LastMoveEffect = (e, o, MoveKind.Trip, dir * power);
    }
}
