using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Weapons and moves for every character with a <see cref="CombatActionComponent"/> (player and enemies alike).
/// Orchestrates the combat concept systems in one step per fighter: the posture check (<see cref="CombatPostureSystem"/>),
/// weaponry (<see cref="CombatWeaponrySystem"/>), aiming (<see cref="StrikeAimSystem"/>), defence
/// (<see cref="DefenseSystem"/>), move and pose-graph play (<see cref="MoveMapSystem"/>, <see cref="PoseGraphSystem"/>),
/// ripostes (<see cref="CounterSystem"/>), sweeps (<see cref="MeleeSweepSystem"/>) and parries
/// (<see cref="ParrySystem"/>). Also forwards the query and debug members older callers read.
///
/// Runs at Main / -65: after input (-75) and movement (-70), before damage (-56) and hit reactions (-55).
/// </summary>
public sealed class CombatActionSystem : EntitySystem
{
    [Dependency] private WeaponGripSystem _grips = default!;
    [Dependency] private BlockSystem _blocks = default!;
    [Dependency] private StrikeContactSystem _contact = default!;
    [Dependency] private ThrowSystem _throws = default!;
    [Dependency] private WeaponReachSystem _reach = default!;
    [Dependency] private WeaponDynamicsSystem _dynamics = default!;
    [Dependency] private CombatPostureSystem _posture = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private CombatTargetSystem _targets = default!;
    [Dependency] private StrikePoseSystem _poses = default!;
    [Dependency] private StrikeAimSystem _aim = default!;
    [Dependency] private BladeContactSystem _bladeContact = default!;
    [Dependency] private MeleeSweepSystem _sweep = default!;
    [Dependency] private ParrySystem _parry = default!;
    [Dependency] private DefenseSystem _defense = default!;
    [Dependency] private MoveMapSystem _moves = default!;
    [Dependency] private CounterSystem _counter = default!;
    [Dependency] private CombatReactionSystem _reaction = default!;
    [Dependency] private FreeLimbStrikeSystem _freeLimb = default!;
    [Dependency] private FeintSystem _feints = default!;
    [Dependency] private DamageSystem _damage = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -65;

    private readonly QueryDescription _query = new QueryDescription().WithAll<CombatActionComponent, TransformComponent>();
    private readonly List<Entity> _entities = new();

    public static CombatActionConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<CombatActionConfigComponent>() ? e.Get<CombatActionConfigComponent>() : new CombatActionConfigComponent();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        _entities.Clear();
        Core.World.Query(in _query, (Entity e) => _entities.Add(e));
        _damage.BeginCombatFrame();
        _targets.BeginCombatFrame();
        _bladeContact.BeginCombatFrame(_entities);
        _sweep.BeginFrame(dt, _entities);
        _defense.SetFrameEntities(_entities);
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        bool crowd = _entities.Count > 40 && eye != default;
        uint frame = Timing.CurFrame;
        try
        {
            foreach (var e in _entities)
            {
                if (!SkeletonHierarchy.IsAlive(e)) continue;
                if (crowd && !e.Has<StartingWeaponComponent>())
                {
                    ref var caFast = ref e.Get<CombatActionComponent>();
                    if (e.Has<DeadComponent>() || (caFast.State == CombatActionState.Idle && e.Has<Asswipe.Shared.Components.Physics.RagdollComponent>() &&
                        e.Get<Asswipe.Shared.Components.Physics.RagdollComponent>().Mode is Asswipe.Shared.Components.Physics.RagdollMode.Limp or Asswipe.Shared.Components.Physics.RagdollMode.Active))
                    {
                        caFast.Intent = default;
                        caFast.FireCooldown = MathF.Max(0f, caFast.FireCooldown - dt);
                        caFast.Blocking = caFast.Ducking = caFast.ChainQueued = caFast.ThrowQueued = false;
                        caFast.Defense = AutoDefense.None;
                        caFast.GuardRaise = 0f;
                        continue;
                    }
                }
                if (!e.Has<NaturalWeaponsComponent>()) AddComponent(e, new NaturalWeaponsComponent());
                if (crowd && (!e.Has<CombatMovementComponent>() || !e.Get<CombatMovementComponent>().PlayerControlled))
                {
                    ref readonly var ca = ref e.Get<CombatActionComponent>();
                    if (ca.State == CombatActionState.Idle && !ca.Blocking && !ca.Intent.Attack && !ca.Intent.Heavy && !ca.Intent.Throw && !ca.Intent.Reload && ca.Intent.SwapTo == null && ca.Intent.SwapStep == 0)
                    {
                        double d2 = (e.Get<TransformComponent>().Position - eye).LengthSquared;
                        double nearSq = _entities.Count > 80 ? 6.0 * 6.0 : 12.0 * 12.0;
                        double farSq = _entities.Count > 80 ? 12.0 * 12.0 : 26.0 * 26.0;
                        if (d2 > nearSq)
                        {
                            uint stride = d2 > farSq ? 3u : 2u;
                            if ((((uint)e.Id + frame) % stride) != 0u) continue;
                            Step(e, MathF.Min(0.1f, dt * stride));
                            continue;
                        }
                    }
                }
                Step(e, dt);
            }
            _throws.Step(dt);
        }
        finally
        {
            _damage.EndCombatFrame();
            _targets.EndCombatFrame();
            _bladeContact.EndCombatFrame();
        }
    }

    [Event]
    public void OnHandChanged(Entity<CombatActionComponent> fighter, ref ActiveHandChangedEvent ev)
    {
        // Never sweep across the body from the old hand to the new one.
        _sweep.ForgetTips(fighter.Owner);
        ref var a = ref fighter.Comp;
        if (a.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Drawing
            or CombatActionState.Throwing or CombatActionState.Swapping or CombatActionState.Reloading)
            CombatRules.EndMoves(ref a);
        a.BlockPoseId = null;
        a.BlockPose = -1;
        a.GuardWeapon = a.GuardPoseId = a.GuardLegsId = null;
        a.GuardPose = -1;
        a.AimLocked = false;
    }

    private void Step(Entity e, float dt)
    {
        ref var a = ref e.Get<CombatActionComponent>();
        // Fast exit for dead or collapsed crowd ragdolls before WeaponView / Grip / Proto config lookups!
        if (_entities.Count > 40 && !e.Has<StartingWeaponComponent>() &&
            (e.Has<DeadComponent>() || (e.Has<Asswipe.Shared.Components.Physics.RagdollComponent>() && e.Get<Asswipe.Shared.Components.Physics.RagdollComponent>().Mode is Asswipe.Shared.Components.Physics.RagdollMode.Limp or Asswipe.Shared.Components.Physics.RagdollMode.Active && a.State == CombatActionState.Idle)))
        {
            a.Intent = default;
            a.FireCooldown = MathF.Max(0f, a.FireCooldown - dt);
            a.Blocking = a.Ducking = a.ChainQueued = a.ThrowQueued = false;
            a.Defense = AutoDefense.None;
            a.GuardRaise = 0f;
            return;
        }
        var weapons = new WeaponView(e);
        _grips.Start(e);
        var intent = a.Intent;
        a.Intent.Attack = a.Intent.HoldToStrike = a.Intent.Heavy = a.Intent.Throw = a.Intent.Reload = a.Intent.Grab = false;
        a.Intent.SwapTo = null;
        a.Intent.SwapStep = 0;
        var cfg = Config(e);

        a.FireCooldown = MathF.Max(0f, a.FireCooldown - dt);
        // Older firearms use combat ammo instead of FirearmComponent.
        if (intent.Attack && e.Has<Asswipe.Shared.Components.Player.AimComponent>() && e.Get<Asswipe.Shared.Components.Player.AimComponent>().Aiming && !e.Has<FirearmComponent>() && a.FireCooldown <= 0f &&
            e.Has<NerveComponent>() && e.Get<NerveComponent>().InPain &&
            _weaponry.CurrentWeapon(e) is { Kind: WeaponKind.Firearm } gun &&
            a.State == CombatActionState.Idle && ActRules.CanAct(e, ActKind.PullTrigger))
            _weaponry.FireRanged(e, ref a, in weapons, gun, 1f);

        // Off the floor (ragdolled, knocked down, dead) or unable to act (pain, a knockout): back to idle, no guard.
        if (_posture.Disabled(e) || !ActRules.CanAct(e))
        {
            if (a.State is CombatActionState.Windup or CombatActionState.Active)
            {
                CombatRules.EndChain(ref a);
                _contact.Clear(e);
                _sweep.ForgetTips(e);
            }
            a.BlockedLockout = _dynamics.OnLine(e) ? 0f : cfg.OffLineLockout;
            a.Defense = AutoDefense.None; a.DefendWeight = a.DefendVelocity = 0f; a.DefendFrom = Entity.Null; a.DefendTimer = -1f;
            a.QueuedStart = false; a.GuardRaise = 0f; a.State = CombatActionState.Idle; a.DrawAmount = 0f;
            a.Blocking = a.Ducking = a.ChainQueued = a.ThrowQueued = false;
            return;
        }
        // Off its feet in any other way (sitting up, getting up, crawling, staggering): no blows. A move already out blends out smoothly.
        if (!_posture.CanStrike(e))
        {
            a.Intent = default;
            intent.Attack = intent.Heavy = intent.Throw = intent.AttackHeld = false;
            if (a.State is CombatActionState.Windup or CombatActionState.Active)
            {
                float reached = a.State == CombatActionState.Active
                    ? Math.Clamp((a.StateLength > 1e-4f ? a.StateTime / a.StateLength : 1f) / 0.75f, 0.15f, 1f)
                    : 0f;
                a.ChainQueued = a.QueuedStart = false;
                a.Feinting = true;
                a.FeintReach = reached;
                CombatRules.Enter(ref a, CombatActionState.Recovery, 0.14f);
                _contact.Clear(e);
                _sweep.ForgetTips(e);
            }
        }
        FeintSystem.Repeat(e, a, _weaponry.CurrentWeapon(e), ref intent);
        // A limb that is bound or held can't go on with its move, or start one: another limb strikes instead.
        if (_freeLimb.CutOff(e, a))
        {
            if (a.State is CombatActionState.Windup or CombatActionState.Active)
            {
                float reached = a.State == CombatActionState.Active
                    ? Math.Clamp((a.StateLength > 1e-4f ? a.StateTime / a.StateLength : 1f) / 0.75f, 0.15f, 1f)
                    : 0f;
                a.ChainQueued = a.QueuedStart = false;
                a.Feinting = true;
                a.FeintReach = reached;
                CombatRules.Enter(ref a, CombatActionState.Recovery, 0.12f);
            }
            else CombatRules.EndChain(ref a);
            _contact.Clear(e);
            _sweep.ForgetTips(e);
        }
        _freeLimb.Restrict(e, a, ref intent);

        // A fighter whose weapon was knocked off its line by a parry can't press another blow in (or have one queued) until
        // the weapon is back on it: its second-order spring (WeaponDynamicsSystem) decides how long, not a timer. BlockedLockout is that flag.
        bool offLine = !_dynamics.OnLine(e);
        a.BlockedLockout = offLine ? cfg.OffLineLockout : 0f;
        if (offLine) { intent.Attack = intent.Heavy = false; a.ChainQueued = a.QueuedStart = false; }
        a.CounterWindow = MathF.Max(0f, a.CounterWindow - dt);
        // Agility: the moves and the guard run at the character's speed. Pain and brain damage slow the limbs (NerveSystem).
        float speed = AttributesComponent.AgilityOf(e) * MathF.Max(cfg.MinSpeedScale, NerveComponent.LimbSpeedScaleOf(e));
        a.Speed = speed;
        // A blow slowed by a guard runs on at what is left of its speed.
        float rate = a.State == CombatActionState.Active && a.StrikeRate > 0f ? a.StrikeRate : 1f;
        if (e.Has<CombatMovementComponent>())
            e.Get<CombatMovementComponent>().InCombat = a.ClinchWith != Entity.Null || BindSystem.IsBound(e) || a.State != CombatActionState.Idle || a.Defense != AutoDefense.None || a.Blocking;
        a.StateTime += a.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery ? dt * speed * rate : dt;
        var weapon = _weaponry.CurrentWeapon(e);
        _feints.Step(e, ref a, weapon, intent);
        bool farThrottle = false;
        float farStepDt = dt;
        if (_entities.Count > 40 && e.Has<Asswipe.Shared.Components.AI.AiComponent>() && e.Has<TransformComponent>())
        {
            var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
            if (eye != default)
            {
                double d2 = (e.Get<TransformComponent>().Position - eye).LengthSquared;
                double nearSq = _entities.Count > 80 ? 10.0 * 10.0 : 20.0 * 20.0;
                double farSq = _entities.Count > 80 ? 18.0 * 18.0 : 36.0 * 36.0;
                if (d2 > nearSq)
                {
                    uint stride = d2 > farSq ? 4u : 2u;
                    farThrottle = (((uint)e.Id + Timing.CurFrame) % stride) != 0u;
                    farStepDt = MathF.Min(0.1f, dt * stride);
                }
            }
        }
        if (!farThrottle) _aim.StepAim(e, ref a, weapon, farStepDt);

        // Guard and duck: only from neutral (or while recovering, which the guard cancels).
        bool canGuard = a.State is CombatActionState.Idle or CombatActionState.Recovery or CombatActionState.Drawing;
        // Auto-defence: from the guard, and mid-move with whatever limbs the move leaves free. A press of attack from the guard goes ahead as a counter.
        bool pressing = intent.Attack || intent.Heavy;
        // Only from neutral or feint pullback: abandoning a strike by releasing LMB immediately re-enables defensive blocking.
        bool defendState = (a.State == CombatActionState.Idle || (a.State == CombatActionState.Recovery && a.Feinting)) && !pressing;
        // Hands on something else (reaching for gear): no guard, no auto-defence.
        bool mayGuard = ActRules.CanAct(e, ActKind.Guard);
        if (mayGuard)
        {
            if (!farThrottle) _defense.StepDefense(e, ref a, farStepDt, speed, defendState && weapon != null && !weapon.IsRanged, intent.Block, _blocks.BusyLimbs(a, weapon, e));
        }
        else
        {
            intent.Block = canGuard = false;
            a.Defense = AutoDefense.None; a.DefendWeight = a.DefendVelocity = 0f; a.DefendFrom = Entity.Null; a.DefendTimer = -1f;
            a.GuardRaise = 0f;
        }
        bool wasBlocking = a.Blocking;
        a.Blocking = (intent.Block && canGuard) || (a.State == CombatActionState.Idle && CombatRules.DefenseBlocks(a));
        // The guard comes up over the guarding weapon's raise time (at agility) and only counts once it is up.
        float raise = _weaponry.DefenderGuard(e)?.GuardRaiseTime ?? 0f;
        if (a.Blocking) a.GuardRaise = raise <= 0f ? 1f : MathF.Min(1f, a.GuardRaise + dt * speed / raise);
        else a.GuardRaise = raise <= 0f ? 0f : MathF.Max(0f, a.GuardRaise - dt * speed / (raise * cfg.GuardLowerScale));
        // An auto-defence block counts once the limb is in the blow's path (its own spring, at agility), whatever the timer.
        if (a.Blocking && !intent.Block && CombatRules.DefenseBlocks(a) && a.DefendWeight >= cfg.AutoDefendFullWeight) a.GuardRaise = 1f;
        a.BlockTime = a.Blocking ? (wasBlocking ? a.BlockTime + dt : 0f) : 0f;
        a.Ducking = intent.Duck && a.State is not (CombatActionState.Windup or CombatActionState.Active or CombatActionState.Staggered);
        if (a.Blocking && a.State == CombatActionState.Recovery) CombatRules.EndChain(ref a);
        // Queue chain inputs during a swing.
        if (a.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery)
        {
            if (intent.Attack) a.ChainQueued = true;
            if (intent.Throw) a.ThrowQueued = true;
        }
        // A strike that is out is committed to its line: the body doesn't turn after an opponent who slips it.
        if (e.Has<CombatMovementComponent>())
        {
            ref var cm = ref e.Get<CombatMovementComponent>();
            cm.Committed = a.State is CombatActionState.Active or CombatActionState.Recovery;
            // The bumper between characters grows with the weapon held (a spear keeps more room than fists).
            cm.WeaponBumperReach = weapon != null ? _reach.MeleeLengthOf(weapon) : 0f;
        }
        // When aiming a firearm, trigger pulls shoot (below) instead of starting a melee spear-graph swing!
        bool aimingFirearm = weapon != null && weapon.Kind == WeaponKind.Firearm
            && e.Has<Asswipe.Shared.Components.Player.AimComponent>()
            && e.Get<Asswipe.Shared.Components.Player.AimComponent>().Aiming;
        // A press just after a parry is a riposte with the hand that parried (or the free hand, unarmed).
        if (!aimingFirearm && (intent.Attack || intent.Heavy) && _counter.TryCounter(e, ref a, weapon, intent)) return;
        if (!aimingFirearm && weapon != null && weapon.HasMoves && _moves.StepMoves(e, ref a, weapon, intent)) return;

        switch (a.State)
        {
            case CombatActionState.Staggered:
                if (a.StateTime >= a.StateLength) a.State = CombatActionState.Idle;
                return;
            case CombatActionState.Swapping:
                if (a.StateTime >= a.StateLength) { _grips.Swap(e, a.SwapFromItem, a.SwapToItem); a.State = CombatActionState.Idle; }
                return;
            case CombatActionState.Reloading:
                if (a.StateTime < a.StateLength) return;
                if (weapon != null && weapons.Current >= 0) weapons.SetAmmo(weapons.Current, weapon.MagazineSize);
                a.State = CombatActionState.Idle;
                return;
            case CombatActionState.Throwing:
                if (a.StateTime >= a.StateLength) _weaponry.Release(e, ref a, in weapons);
                return;
            case CombatActionState.Windup:
                if (a.StateTime < a.StateLength) return;
                var windupAtk = CombatRules.CurrentAttack(weapon, a);
                float activeSec = windupAtk != null ? AttackChain.Timing(windupAtk).Active
                    : (TryStyleTechniqueSpec(e, out var wSpec) ? wSpec.ActiveSec : cfg.DefaultActiveTime);
                CombatRules.Enter(ref a, CombatActionState.Active, activeSec);
                (a.HitThisSwing ??= new List<Entity>()).Clear();
                _sweep.BeginSwing(e, weapon, a);
                return;
            case CombatActionState.Active:
            {
                var atk = CombatRules.CurrentAttack(weapon, a);
                CombatTechniqueSpec activeSpec = default;
                bool hasStyleSpec = atk == null && TryStyleTechniqueSpec(e, out activeSpec);
                if (hasStyleSpec)
                {
                    var styleCost = e.Has<CombatStyleComponent>()
                        ? e.Get<CombatStyleComponent>().CurrentCost(weapon != null && weapon.Kind != WeaponKind.Unarmed)
                        : StyleFamiliarityCost.Mastered;
                    atk = BuildProceduralAttack(in activeSpec, in styleCost);
                }
                // Grips, shoves and trips (ClinchSystem) are not blows: nothing is swept for a hit.
                if (weapon != null && atk != null && (!farThrottle || a.StateTime >= a.StateLength))
                {
                    if (atk.Kind == MoveKind.Strike) _sweep.SweepWindow(e, ref a, weapon, atk);
                    a = ref e.Get<CombatActionComponent>(); // ApplyHit may add components to the target only, but stay safe
                }
                if (a.State == CombatActionState.Active && a.StateTime >= a.StateLength)
                {
                    var recCost = hasStyleSpec && e.Has<CombatStyleComponent>()
                        ? e.Get<CombatStyleComponent>().CurrentCost(weapon != null && weapon.Kind != WeaponKind.Unarmed)
                        : StyleFamiliarityCost.Mastered;
                    float recSec = hasStyleSpec ? activeSpec.RecoverySec * recCost.RecoveryMult
                        : (atk != null ? AttackChain.Timing(atk).Recovery : cfg.DefaultRecoveryTime);
                    CombatRules.Enter(ref a, CombatActionState.Recovery, recSec);
                    if (hasStyleSpec && e.Has<CombatStyleComponent>() && a.HitThisSwing is { Count: > 0 })
                        e.Get<CombatStyleComponent>().RecordPractice(weapon != null && weapon.Kind != WeaponKind.Unarmed, 0.015f);
                    if (atk is not { Kind: MoveKind.Strike }) return;
                    var finished = new StrikeFinishedEvent(a.StrikeTarget);
                    EventBus.Raise(e, ref finished);
                }
                return;
            }
            case CombatActionState.Recovery:
                if (intent.SwapTo != null || intent.SwapStep != 0) { CombatRules.EndChain(ref a); ClearStyleTechnique(e); _weaponry.StartSwap(e, ref a, in weapons, intent); return; }
                if (a.ThrowQueued && CombatRules.CanThrow(weapon)) { a.ChainCount = a.ComboIndex + 2; ClearStyleTechnique(e); _weaponry.StartThrow(e, ref a, chained: true); return; }
                if (a.ChainQueued && a.StateTime >= a.StateLength * 0.45f && weapon != null && !weapon.IsRanged && !weapon.HasMoves)
                {
                    if (StartProceduralMelee(e, ref a, weapon, intent.Direction, intent.Heavy || a.HeavyAttack, chained: true))
                        return;
                }
                if (a.StateTime >= a.StateLength) { CombatRules.EndChain(ref a); ClearStyleTechnique(e); }
                return;
            case CombatActionState.Drawing:
                if (intent.AttackHeld) { a.DrawAmount = MathF.Min(1f, a.DrawAmount + dt / _weaponry.DrawSeconds(e, weapon)); return; }
                if (weapon != null) _weaponry.FireRanged(e, ref a, in weapons, weapon, _weaponry.DrawSpeedScale(e, a.DrawAmount));
                a.DrawAmount = 0f; a.State = CombatActionState.Idle;
                return;
        }
        // Idle.
        if (intent.SwapTo != null || intent.SwapStep != 0) { _weaponry.StartSwap(e, ref a, in weapons, intent); return; }
        if (weapon == null || (a.Blocking && intent.Block)) return;
        if (intent.Throw && CombatRules.CanThrow(weapon)) { _weaponry.StartThrow(e, ref a, chained: false); return; }
        // A Receiver-style firearm (FirearmComponent) is worked step by step by FirearmSystem instead.
        if (weapon.Kind == WeaponKind.Firearm && e.Has<FirearmComponent>()) return;
        if (weapon.IsRanged && (weapon.Kind != WeaponKind.Firearm || e.Has<Asswipe.Shared.Components.Player.AimComponent>() && e.Get<Asswipe.Shared.Components.Player.AimComponent>().Aiming))
        {
            int count = weapons.Current >= 0 ? weapons.AmmoAt(weapons.Current) : 0;
            if (weapon.Kind == WeaponKind.Firearm && (intent.Reload || (intent.Attack && count <= 0))) { CombatRules.Enter(ref a, CombatActionState.Reloading, weapon.ReloadTime); return; }
            if (weapon.Kind == WeaponKind.Bow && (intent.AttackHeld || intent.Attack) && count > 0) { CombatRules.Enter(ref a, CombatActionState.Drawing, 0f); a.DrawAmount = 0f; return; }
            if (weapon.Kind == WeaponKind.Firearm && intent.Attack && a.FireCooldown <= 0f && count > 0) _weaponry.FireRanged(e, ref a, in weapons, weapon, 1f);
        }
        // Unified procedural melee (Western Longsword, Eastern Kenjutsu, Unarmed Boxing/Muay Thai/Judo):
        if (!weapon.IsRanged && !weapon.HasMoves && (intent.Attack || intent.Heavy))
            StartProceduralMelee(e, ref a, weapon, intent.Direction, intent.Heavy, chained: false);
    }

    private bool StartProceduralMelee(Entity e, ref CombatActionComponent a, CombatWeaponPrototype weapon, MoveDirection dir, bool heavy, bool chained)
    {
        if (!e.Has<CombatStyleComponent>())
            AddComponent(e, new CombatStyleComponent());
        ref var style = ref e.Get<CombatStyleComponent>();
        bool armed = weapon.Kind != WeaponKind.Unarmed;
        int nextCombo = chained ? (a.ComboIndex + 1) % 6 : 0;
        var spec = CombatStyleCatalog.ResolveTechnique(
            style.SwordStyle, style.UnarmedStyle, style.GripStyle,
            armed, dir, heavy, a.ClinchWith != Entity.Null, nextCombo);
        if (spec.Kind == CombatTechniqueKind.None) return false;

        style.ActiveTechnique = spec.Kind;
        style.TechniquePhase = 0f;
        style.ActiveGuard = spec.FollowGuard;
        var cost = style.CurrentCost(armed);
        style.ActiveCost = cost;

        a.HeavyAttack = heavy;
        a.ComboIndex = nextCombo;
        a.ChainCount = chained ? a.ChainCount + 1 : 1;
        a.ChainQueued = false;
        a.Feinting = false;
        a.ThrowQueued = false;
        CombatRules.Enter(ref a, CombatActionState.Windup, spec.WindupSec * cost.WindupMult);
        return true;
    }

    private static bool TryStyleTechniqueSpec(Entity e, out CombatTechniqueSpec spec)
    {
        if (e.Has<CombatStyleComponent>())
        {
            var kind = e.Get<CombatStyleComponent>().ActiveTechnique;
            if (kind != CombatTechniqueKind.None)
            {
                spec = CombatStyleCatalog.SpecOf(kind);
                return true;
            }
        }
        spec = default;
        return false;
    }

    private static void ClearStyleTechnique(Entity e)
    {
        if (!e.Has<CombatStyleComponent>()) return;
        ref var style = ref e.Get<CombatStyleComponent>();
        if (!style.PreviewOverride)
        {
            style.ActiveTechnique = CombatTechniqueKind.None;
            style.TechniquePhase = 0f;
        }
    }

    private static AttackDefinition BuildProceduralAttack(in CombatTechniqueSpec spec, in StyleFamiliarityCost cost) => new()
    {
        Limb = spec.Limb,
        Height = spec.Height,
        DamageScale = spec.DamageScale * cost.DamageMult,
        BalancePush = spec.BalancePush * cost.DamageMult,
        Kind = MoveKind.Strike,
        SpeedScale = 1f / MathF.Max(0.5f, cost.WindupMult),
    };

    // =========================================================================================================
    // Forwarding facade (external callers, tests and debug read these from the combat step)
    // =========================================================================================================
    public CombatWeaponPrototype? CurrentWeapon(Entity e) => _weaponry.CurrentWeapon(e);
    public CombatModifierEvent ModifiersOf(Entity e) => _weaponry.ModifiersOf(e);
    public CombatRollResult RollAttack(ref SharedRandom random, Entity attacker, Entity defender) => _weaponry.RollAttack(ref random, attacker, defender);
    public bool CanStrike(Entity e) => _posture.CanStrike(e);
    public float NearestOpponent(Entity e, out Entity target) => _targets.NearestOpponent(e, out target);
    public void Stagger(Entity e, float scale, float recoilImpulse) => _reaction.Stagger(e, scale, recoilImpulse);
    public float SweepRadius { get => _sweep.SweepRadius; set => _sweep.SweepRadius = value; }
    public float UnarmedSweepRadius { get => _sweep.UnarmedSweepRadius; set => _sweep.UnarmedSweepRadius = value; }
    public float BaseSweepRadius(CombatWeaponPrototype w) => _sweep.BaseSweepRadius(Entity.Null, w);
    public List<(Vector3D<double> From, Vector3D<double> To)> LastSweeps => _sweep.LastSweeps;
    public List<MeleeSweepSystem.SweepRecord> RecentSweeps => _sweep.RecentSweeps;
    public float SweepClock { get => _sweep.SweepClock; set => _sweep.SweepClock = value; }
    public (float Closing, float Nominal, float Scale) LastUnarmedImpact => _sweep.LastUnarmedImpact;
    public List<string> LastStrikeBones => _sweep.LastStrikeBones;
    public (string Name, bool Chained) LastMove => _moves.LastMove;
    public (Entity From, Entity To, string Move, float Eta) LastSignal => _moves.LastSignal;
    public (float Distance, bool Kick) LastUnarmedChoice => _moves.LastUnarmedChoice;
    public int PickMove(Entity e, CombatWeaponPrototype w, IEnumerable<int> candidates, MoveInput input, MoveDirection dir, AttackHeight? want = null) => _moves.PickMove(e, w, candidates, input, dir, want);
    public List<string> OfferedLinks(Entity e, CombatWeaponPrototype w, int from) => _moves.OfferedLinks(e, w, from);
    public (string Name, AttackHeight Want, AttackHeight Band, int ByDistance, int Drawn) LastStrikePick => _poses.LastStrikePick;
    public PoseStrike? PoseStrikeOf(AttackDefinition atk) => _poses.PoseStrikeOf(atk);
    public AttackHeight StrikeBand(AttackDefinition atk) => _poses.StrikeBand(atk);
    public float StrikeDistance(AttackDefinition atk) => _poses.StrikeDistance(atk);
    public bool ClosestVital(Entity e, Entity target, out AttackHeight band, out string spot, out float distance) => _poses.ClosestVital(e, target, out band, out spot, out distance);
    public (Entity Attacker, string Spot, Vector3D<double> Point) LastLock => _aim.LastLock;
    public (Entity Attacker, string Spot, Vector3D<double> Point, Vector3D<double> PosedTip) LastAim => _aim.LastAim;
    public bool PredictStrike(Entity attacker, AttackDefinition atk, out Vector3D<double> root, out Vector3D<double> tip) => _aim.PredictStrike(attacker, atk, out root, out tip);
    public (AutoDefense Defense, Entity From) LastDefense => _defense.LastDefense;
    public (bool CanBlock, bool CanEvade, float Remaining, float BlockTime) LastBlockDecision => _defense.LastBlockDecision;
    public (bool Low, float Side, int Busy) LastBlockLimb => _defense.LastBlockLimb;
    public ParryReport LastParry => _parry.LastParry;
    public int ParryCount => _parry.ParryCount;
    public (float Weight, float Velocity, bool Intercepting, float SignalLeft) LastParryTiming => _parry.LastParryTiming;
    public Dictionary<string, float> WearTally => _parry.WearTally;
    public (float In, float Out) LastBlockSpeeds => _parry.LastBlockSpeeds;
    public event Action<ParryContactMessage>? ParryReported { add => _parry.ParryReported += value; remove => _parry.ParryReported -= value; }
    public WeaponSpringProfile SpringOf(Entity e, CombatWeaponPrototype w, AttackLimb limb) => _bladeContact.SpringOf(e, w, limb);
    public Vector3 WeaponOffsetOf(Entity e, AttackLimb limb) => _bladeContact.WeaponOffsetOf(e, limb);
    public bool WeaponOnLine(Entity e, bool left) => _bladeContact.WeaponOnLine(e, left);
    public Vector3 WeaponVelocityOf(Entity e, bool left) => _bladeContact.WeaponVelocityOf(e, left);
    public float GuardBladeLength(Entity e) => _bladeContact.GuardBladeLength(e);
    public (Entity From, Entity At, AttackLimb Hand, string Move, string Spot) LastCounter => _counter.LastCounter;
    public int CounterCount => _counter.CounterCount;
    public const float LinkPoint = MoveMapConfigComponent.DefaultLinkPoint;
    public static Vector3D<double> BodyPosition(Entity o, in TransformComponent ot) => CombatRules.BodyPosition(o, ot);
    public static bool IsDown(Entity o) => CombatRules.IsDown(o);
    public static AttackDefinition? CurrentAttack(CombatWeaponPrototype? w, in CombatActionComponent a) => CombatRules.CurrentAttack(w, a);
    public static Limb LimbOf(AttackLimb l) => CombatRules.LimbOf(l);
    internal static bool LeftLimb(AttackLimb l) => CombatRules.LeftLimb(l);
    internal static bool LegLimb(AttackLimb l) => CombatRules.LegLimb(l);
    internal static bool IsBody(string bone) => CombatRules.IsBody(bone);
    internal static void EnsureSeed(Entity e, ref CombatActionComponent a) => CombatRules.EnsureSeed(e, ref a);
    public static void ForgetUntouched<T>(List<T> hitThisSwing, HashSet<T> touched) => CombatRules.ForgetUntouched(hitThisSwing, touched);
    public static AttackDefinition? GuardNodeOf(CombatWeaponPrototype w, in CombatActionComponent a) => CombatRules.GuardNodeOf(w, a);
    public static Vector3 AimShift(Entity rig, in CombatActionComponent a, float strike) => StrikeAimSystem.AimShift(rig, a, strike);
    public static Vector3D<double> PoseAimTarget(Entity rig, in CombatActionComponent a, PoseStrikeEffector limb) => StrikePoseSystem.PoseAimTarget(rig, a, limb);
    public static Vector3D<double> PoseAimHand(Entity rig, in CombatActionComponent a, PoseStrikeEffector limb) => StrikePoseSystem.PoseAimHand(rig, a, limb);
    public static bool Steerable(string bone) => StrikePoseSystem.Steerable(bone);
    public static AttackDefinition? StrikeOf(CombatWeaponPrototype w, AttackDefinition node) => StrikePoseSystem.StrikeOf(w, node);
    public static string? MatchedSpot(in CombatActionComponent a, AttackHeight strikeBand) => StrikePoseSystem.MatchedSpot(a, strikeBand);
    public static string PoseSpot(AttackDefinition atk, PoseStrike strike) => StrikePoseSystem.PoseSpot(atk, strike);
    public static MoveTier TierOf(AttackDefinition m) => MoveMapSystem.TierOf(m);
    public static MoveTier NextTier(MoveTier from) => MoveMapSystem.NextTier(from);
}
