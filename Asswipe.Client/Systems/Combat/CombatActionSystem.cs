using Asswipe.Shared.Components.Body;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>A thrown weapon in flight.</summary>
public sealed class ThrownProjectile
{
    public Entity Thrower;
    public string Weapon = string.Empty;
    public Vector3D<double> Position;
    public Vector3 Velocity;
    public DamageInput Input;
    public float Age;
    public AppliedHit? Hit;
}

/// <summary>
/// Weapons and moves for every character with a <see cref="CombatActionComponent"/> (player and enemies alike):
///
/// <list type="bullet">
/// <item><b>Loadout</b>: swap between slots (firearm, bow, blade, blunt, throwables) with each weapon's draw time; a swap
/// cancels attack recovery. Thrown or emptied slots fall back to the next weapon or to fists.</item>
/// <item><b>Melee chains</b>: light attacks run the weapon's combo (windup, active, recovery), an attack pressed during a
/// swing queues the next link, and heavy attacks hit harder. Each active window sweeps the bone colliders in front
/// (DamageSystem.Raycast with a sweep radius) and hits each target once.</item>
/// <item><b>Cut-to-throw</b>: throw pressed during a swing cancels its recovery into a quick throw of the weapon in hand
/// (bonus speed for chaining). Thrown weapons fly ballistically and hit through the same damage model.</item>
/// <item><b>Guns and bows</b>: fire the slot's ammo through DamageSystem.Fire (magazines and reloads; bows draw while
/// attack is held, and a partial draw shoots a slower arrow).</item>
/// <item><b>Defense</b>: hold block to raise the guard (shield in the offhand, else the weapon or fists); raising it just
/// before a hit parries it; duck lowers under high attacks. DamageSystem applies these through DefenseRules; this system
/// staggers attackers on parries and blade recoil, and defenders on guard breaks.</item>
/// </list>
///
/// Runs at Main / -65: after input (-75) and movement (-70), before damage (-56) and hit reactions (-55).
/// </summary>
public sealed partial class CombatActionSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private Asswipe.Shared.EntityEffects.EntityEffectSystem _effects = default!;
    [Dependency] private HitReactionSystem _reactions = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private Asswipe.Client.Systems.Animation.AttackAnimationSystem _attackAnim = default!;
    [Dependency] private WeaponDynamicsSystem _dynamics = default!;
    [Dependency] private HeldWeaponViewSystem _heldWeapons = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -65;

    public float ThrowWindup = 0.16f;
    public float ChainedThrowWindup = 0.06f;
    public float ChainedThrowSpeedBonus = 1.25f;
    /// <summary>Default sweep radius of an armed blow (m); a weapon's own <see cref="CombatWeaponPrototype.SweepRadius"/> overrides it.</summary>
    public float SweepRadius = 0.22f;
    /// <summary>Default sweep radius of a fist or foot (m): about the fist itself. A weapon's own <see cref="CombatWeaponPrototype.SweepRadius"/> overrides it.</summary>
    public float UnarmedSweepRadius = 0.08f;
    public float Gravity = 9.81f;

    private readonly QueryDescription _query = new QueryDescription().WithAll<CombatActionComponent, TransformComponent>();
    private readonly List<Entity> _entities = new();

    public readonly List<ThrownProjectile> Projectiles = new();
    /// <summary>Recently landed throws (tests, debug).</summary>
    public readonly List<ThrownProjectile> Landed = new();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        _dt = dt;
        SweepClock += dt;
        _entities.Clear();
        Core.World.Query(in _query, (Entity e) => _entities.Add(e));
        foreach (var e in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            if (!e.Has<HandsComponent>()) AddComponent(e, new HandsComponent());
            Step(e, dt);
        }
        StepProjectiles(dt);
    }

    // =========================================================================================================
    // Weapons
    // =========================================================================================================

    public CombatWeaponPrototype? CurrentWeapon(Entity e)
    {
        if (!e.Has<HandsComponent>()) return Proto.TryIndex<CombatWeaponPrototype>("Fists");
        ref var l = ref e.Get<HandsComponent>();
        if (l.Current >= 0 && l.Current < l.Count && !l.ThrownAt(l.Current) && l.IdAt(l.Current) != null)
            return Proto.TryIndex<CombatWeaponPrototype>(l.IdAt(l.Current)!);
        var un = HandsComponent.UnarmedOf(e);
        return un.IsValid ? Proto.TryIndex<CombatWeaponPrototype>(un.Id!) : null;
    }

    /// <summary>The fighter's flat attack roll, defense roll and speed modifiers: what the subscribers of <see cref="CombatModifierEvent"/> make of them.</summary>
    public CombatModifierEvent ModifiersOf(Entity e)
    {
        var ev = new CombatModifierEvent(e);
        RaiseLocalEvent(ref ev);
        // The moveset's flat penalty, until the fighter is proficient in it.
        var mw = CurrentWeapon(e);
        if (mw is { MovesetPenalty: not 0 } w
            && !(e.Has<Asswipe.Shared.Components.Skills.ProficienciesComponent>() && e.Get<Asswipe.Shared.Components.Skills.ProficienciesComponent>().IsProficient(w.MovesetId)))
        {
            ev.AttackRoll += w.MovesetPenalty; ev.DefenseRoll += w.MovesetPenalty; ev.Speed += w.MovesetPenalty;
        }
        return ev;
    }

    /// <summary>
    /// Rolls an attack against a defense, asking both fighters for their flat roll modifiers first.
    /// </summary>
    public CombatRollResult RollAttack(ref SharedRandom random, Entity attacker, Entity defender) =>
        CombatRoll.Resolve(ref random, ModifiersOf(attacker).AttackRoll, ModifiersOf(defender).DefenseRoll);

    /// <summary>Rounds / copies a weapon starts with.</summary>
    private static int StartingAmmo(CombatWeaponPrototype? w) =>
        w == null ? 0 : w.Kind == WeaponKind.Firearm ? w.MagazineSize : w.Count > 0 ? w.Count : w.Kind == WeaponKind.Bow ? 20 : 1;

    /// <summary>Turns the weapons a prototype authored (<c>slots: [Sword]</c>) into item entities, each carrying its own ammunition.</summary>
    public void EnsureItems(ref HandsComponent l)
    {
        if (l.Carry.Count == 0) { l.Carried ??= new List<Entity>(); return; }
        l.Carried ??= new List<Entity>();
        foreach (var slot in l.Carry)
        {
            string id = slot.Id ?? string.Empty;
            var item = SpawnEntity();
            AddComponent(item, new WeaponItemComponent { Weapon = id, Ammo = StartingAmmo(Proto.TryIndex<CombatWeaponPrototype>(id)) });
            l.Carried.Add(item);
        }
        l.Carry.Clear();
    }

    private void InitLoadout(ref HandsComponent l)
    {
        l.Current = -1;
        for (int i = 0; i < l.Count && !string.IsNullOrEmpty(l.Wield); i++) if (l.IdAt(i) == l.Wield) { l.Current = i; break; }
        l.Initialized = true;
    }

    // =========================================================================================================
    // Per character
    // =========================================================================================================

    /// <summary>The weapon (or shield, or fists) a character guards with.</summary>
    private CombatWeaponPrototype? DefenderGuard(Entity e)
    {
        if (!e.Has<HandsComponent>()) return null;
        ref var l = ref e.Get<HandsComponent>();
        CombatWeaponPrototype? inHand = null;
        if (l.Current >= 0 && l.Current < l.Count && !l.ThrownAt(l.Current) && l.IdAt(l.Current) != null)
            inHand = Proto.TryIndex<CombatWeaponPrototype>(l.IdAt(l.Current)!);
        CombatWeaponPrototype? guard = null;
        var off = HandsComponent.OffhandOf(e);
        if (off.IsValid && !(inHand?.TwoHanded ?? false)) guard = Proto.TryIndex<CombatWeaponPrototype>(off.Id!);
        guard ??= inHand;
        var un = HandsComponent.UnarmedOf(e);
        if (guard == null && un.IsValid) guard = Proto.TryIndex<CombatWeaponPrototype>(un.Id!);
        return guard;
    }

    private static bool Disabled(Entity e) =>
        (e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp)
        || (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().KnockedDown || e.Get<HitReactionComponent>().Dead))
        || e.Has<DeadComponent>();

    /// <summary>The head must be at least this high (m) above the feet's root to strike: lower, the body is sitting, kneeling or lying.</summary>
    public float StrikeMinHeadHeight = 0.95f;
    /// <summary>Most the trunk (hips to chest) may lean off the character's up (degrees) to strike.</summary>
    public float StrikeMaxTrunkTilt = 50f;

    private readonly Dictionary<string, Entity> _uprightBones = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a character is up on its feet and fighting: not getting up off the floor, not staggering, not low (prone,
    /// crawling), and its posed head high and trunk upright. A body sitting up, rolling over or pushing itself off the floor
    /// can't throw a blow, whatever its action state says.
    /// </summary>
    public bool CanStrike(Entity e)
    {
        if (e.Has<CombatMovementComponent>())
        {
            ref readonly var m = ref e.Get<CombatMovementComponent>();
            if (m.GettingUp || m.Mode == MovementMode.Disabled || m.Woozy > 0.25f) return false;
        }
        if (e.Has<HitReactionComponent>())
        {
            ref readonly var hr = ref e.Get<HitReactionComponent>();
            if (hr.KnockedDown || hr.Stumbling || hr.RightingTime > 0f || hr.Dying) return false;
        }
        if (e.Has<RagdollComponent>() && e.Get<RagdollComponent>() is { } r && (r.Mode is RagdollMode.Active or RagdollMode.Limp || (r.Mode == RagdollMode.Animated && r.PhysicsWeight > 0.3f)))
            return false;
        if (!e.Has<TransformComponent>()) return true;
        _uprightBones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(e, _uprightBones);
        var t = e.Get<TransformComponent>();
        Vector3 up = Up(t);
        if (_uprightBones.TryGetValue("head", out var head) && SkeletonHierarchy.IsAlive(head))
        {
            float h = Vector3.Dot((SkeletonHierarchy.ComputeWorldMatrix(head).GetTranslation() - t.Position).ToFloat(), up);
            if (float.IsFinite(h) && h < StrikeMinHeadHeight) return false;
        }
        if (_uprightBones.TryGetValue("hips", out var hips) && _uprightBones.TryGetValue("chest", out var chest)
            && SkeletonHierarchy.IsAlive(hips) && SkeletonHierarchy.IsAlive(chest))
        {
            Vector3 trunk = (SkeletonHierarchy.ComputeWorldMatrix(chest).GetTranslation() - SkeletonHierarchy.ComputeWorldMatrix(hips).GetTranslation()).ToFloat();
            if (trunk.LengthSquared() > 1e-6f && Vector3.Dot(Vector3.Normalize(trunk), up) < MathF.Cos(StrikeMaxTrunkTilt * MathF.PI / 180f)) return false;
        }
        return true;
    }

    private void Step(Entity e, float dt)
    {
        ref var loadout = ref e.Get<HandsComponent>();
        EnsureItems(ref loadout);
        if (!loadout.Initialized) InitLoadout(ref loadout);
        SyncWielded(e);
        ref var a = ref e.Get<CombatActionComponent>();
        var intent = a.Intent;
        a.Intent.Attack = a.Intent.Heavy = a.Intent.Throw = a.Intent.Reload = false;
        a.Intent.SwapTo = null;
        a.Intent.SwapStep = 0;

        if (Disabled(e))
        {
            a.BlockedLockout = _dynamics.OnLine(e) ? 0f : 0.05f;
            a.Defense = AutoDefense.None; a.DefendWeight = a.DefendVelocity = 0f; a.DefendFrom = Entity.Null; a.DefendTimer = -1f;
            a.QueuedStart = false;
            a.GuardRaise = 0f;
            a.State = CombatActionState.Idle;
            a.Blocking = a.Ducking = a.ChainQueued = a.ThrowQueued = false;
            a.DrawAmount = 0f;
            return;
        }

        // Off its feet in any other way (sitting up, getting up, crawling, staggering): no blows. A move already out is cut off.
        if (!CanStrike(e))
        {
            a.Intent = default;
            intent.Attack = intent.Heavy = intent.Throw = intent.AttackHeld = false;
            if (a.State is CombatActionState.Windup or CombatActionState.Active)
            {
                EndChain(ref a);
                ClearContact(e);
                ForgetTips(e);
            }
        }

        a.FireCooldown = MathF.Max(0f, a.FireCooldown - dt);
        // A fighter whose weapon was knocked off its line by a parry can't press another blow in (or have one queued) until
        // the weapon is back on it: its second-order spring (WeaponDynamicsSystem) decides how long, not a timer, so a heavy
        // weapon knocked hard stays open longest. BlockedLockout is just that flag.
        bool offLine = !_dynamics.OnLine(e);
        a.BlockedLockout = offLine ? 0.05f : 0f;
        if (offLine)
        {
            intent.Attack = intent.Heavy = false;
            a.ChainQueued = a.QueuedStart = false;
        }
        a.CounterWindow = MathF.Max(0f, a.CounterWindow - dt);
        // Agility: the moves and the guard run at the character's speed.
        // Pain and brain damage slow the limbs (NerveSystem), multiplying with it.
        float speed = AttributesComponent.AgilityOf(e) * MathF.Max(0.05f, NerveComponent.LimbSpeedScaleOf(e));
        a.Speed = speed;
        // A blow slowed by a guard runs on at what is left of its speed.
        float rate = a.State == CombatActionState.Active && a.StrikeRate > 0f ? a.StrikeRate : 1f;
        if (e.Has<CombatMovementComponent>())
            e.Get<CombatMovementComponent>().InCombat = a.State != CombatActionState.Idle || a.Defense != AutoDefense.None || a.Blocking;
        a.StateTime += a.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery
            ? dt * speed * rate : dt;
        var weapon = CurrentWeapon(e);
        FeedWeaponBody(e, weapon);
        StepAim(e, ref a, weapon, dt);

        // Guard and duck: only from neutral (or while recovering, which the guard cancels).
        bool canGuard = a.State is CombatActionState.Idle or CombatActionState.Recovery or CombatActionState.Drawing;
        // Auto-defence: from the guard, and mid-move with whatever limbs the move leaves free (a high blow with a free hand,
        // a low one with a free foot). A press of attack from the guard goes ahead as a counter.
        bool pressing = intent.Attack || intent.Heavy;
        // Only from neutral: every pose of the graph is full body, so a guard that claimed a limb mid-move would override the
        // strike's own animation.
        bool defendState = a.State == CombatActionState.Idle && !pressing;
        StepDefense(e, ref a, dt, speed, defendState && weapon != null && !weapon.IsRanged, intent.Block, BusyLimbs(a, weapon));
        bool wasBlocking = a.Blocking;
        a.Blocking = (intent.Block && canGuard) || (a.State == CombatActionState.Idle && DefenseBlocks(a));
        // The guard comes up over the guarding weapon's raise time (at agility) and only counts once it is up.
        float raise = DefenderGuard(e)?.GuardRaiseTime ?? 0f;
        if (a.Blocking) a.GuardRaise = raise <= 0f ? 1f : MathF.Min(1f, a.GuardRaise + dt * speed / raise);
        else a.GuardRaise = raise <= 0f ? 0f : MathF.Max(0f, a.GuardRaise - dt * speed / (raise * 1.5f));
        // An auto-defence block counts once the limb is in the blow's path (its own spring, at agility), whatever the timer.
        if (a.Blocking && !intent.Block && DefenseBlocks(a) && a.DefendWeight >= 0.85f) a.GuardRaise = 1f;
        a.BlockTime = a.Blocking ? (wasBlocking ? a.BlockTime + dt : 0f) : 0f;
        a.Ducking = intent.Duck && a.State is not (CombatActionState.Windup or CombatActionState.Active or CombatActionState.Staggered);
        if (a.Blocking && a.State == CombatActionState.Recovery) EndChain(ref a);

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
            cm.WeaponBumperReach = weapon != null ? MeleeLengthOf(weapon) : 0f;
        }

        // A press just after a parry is a riposte with the hand that parried (or the free hand, unarmed).
        if ((intent.Attack || intent.Heavy) && TryCounter(e, ref a, weapon, intent)) return;
        if (weapon != null && weapon.IsPoseGraph) { if (StepGraph(e, ref a, weapon, intent)) return; }
        else if (weapon != null && weapon.HasMoves && StepMoves(e, ref a, weapon, intent)) return;

        switch (a.State)
        {
            case CombatActionState.Staggered:
                if (a.StateTime >= a.StateLength) a.State = CombatActionState.Idle;
                return;

            case CombatActionState.Swapping:
                if (a.StateTime >= a.StateLength) { loadout.Current = a.SwapTarget; a.State = CombatActionState.Idle; }
                return;

            case CombatActionState.Reloading:
                if (a.StateTime >= a.StateLength)
                {
                    if (weapon != null && loadout.Current >= 0) loadout.SetAmmo(loadout.Current, weapon.MagazineSize);
                    a.State = CombatActionState.Idle;
                }
                return;

            case CombatActionState.Throwing:
                if (a.StateTime >= a.StateLength) Release(e, ref a, ref loadout);
                return;

            case CombatActionState.Windup:
                if (a.StateTime >= a.StateLength)
                {
                    var atk = CurrentAttack(weapon, a);
                    Enter(ref a, CombatActionState.Active, atk != null ? AttackChain.Timing(atk).Active : 0.1f);
                    (a.HitThisSwing ??= new List<Entity>()).Clear();
                    ForgetTips(e);
                }
                return;

            case CombatActionState.Active:
            {
                var atk = CurrentAttack(weapon, a);
                // Held in a bind: the blow is stopped at the contact, so the blow does not sweep again.
                if (weapon != null && atk != null)
                {
                    // Grips, shoves and trips (ClinchSystem) are not blows: nothing is swept for a hit.
                    if (atk.Kind == MoveKind.Strike)
                    {
                        // A sweep that leaves a target can hit it again when it comes back: whoever this frame's sweep did not touch is
                        // forgotten from the swing's hit list.
                        _touched.Clear();
                        Sweep(e, ref a, weapon, atk);
                        if (a.HitThisSwing != null) ForgetUntouched(a.HitThisSwing, _touched);
                    }
                    a = ref e.Get<CombatActionComponent>(); // ApplyHit may add components to the target only, but stay safe
                }
                if (a.State == CombatActionState.Active && a.StateTime >= a.StateLength) Enter(ref a, CombatActionState.Recovery, atk != null ? AttackChain.Timing(atk).Recovery : 0.2f);
                return;
            }

            case CombatActionState.Recovery:
            {
                if (intent.SwapTo != null || intent.SwapStep != 0) { EndChain(ref a); StartSwap(ref a, ref loadout, intent); return; }
                if (a.ThrowQueued && CanThrow(weapon)) { a.ChainCount = a.ComboIndex + 2; StartThrow(ref a, chained: true); return; }
                if (a.StateTime >= a.StateLength) EndChain(ref a);
                return;
            }

            case CombatActionState.Drawing:
                if (intent.AttackHeld) { a.DrawAmount = MathF.Min(1f, a.DrawAmount + dt / MathF.Max(0.05f, weapon?.DrawSeconds ?? 0.6f)); return; }
                if (weapon != null) FireRanged(e, ref a, ref loadout, weapon, 0.3f + 0.7f * a.DrawAmount);
                a.DrawAmount = 0f;
                a.State = CombatActionState.Idle;
                return;
        }

        // Idle.
        if (intent.SwapTo != null || intent.SwapStep != 0) { StartSwap(ref a, ref loadout, intent); return; }
        if (weapon == null || (a.Blocking && intent.Block)) return;

        if (intent.Throw && CanThrow(weapon)) { StartThrow(ref a, chained: false); return; }

        // A Receiver-style firearm (FirearmComponent) is worked step by step by FirearmSystem instead.
        if (weapon.Kind == WeaponKind.Firearm && e.Has<Asswipe.Shared.Components.Weapons.FirearmComponent>()) return;

        if (weapon.IsRanged)
        {
            int count = loadout.Current >= 0 ? loadout.AmmoAt(loadout.Current) : 0;
            if (weapon.Kind == WeaponKind.Firearm && (intent.Reload || (intent.Attack && count <= 0)))
            {
                Enter(ref a, CombatActionState.Reloading, weapon.ReloadTime);
                return;
            }
            if (weapon.Kind == WeaponKind.Bow && (intent.AttackHeld || intent.Attack) && count > 0)
            {
                Enter(ref a, CombatActionState.Drawing, 0f);
                a.DrawAmount = 0f;
                return;
            }
            if (weapon.Kind == WeaponKind.Firearm && intent.Attack && a.FireCooldown <= 0f && count > 0)
                FireRanged(e, ref a, ref loadout, weapon, 1f);
            return;
        }

        // Melee: every weapon fights from its pose graph (StepGraph), which has already picked any move.
    }

    // =========================================================================================================
    // Opponents
    // =========================================================================================================

    /// <summary>How far round from the facing an opponent still counts as in front (degrees).</summary>
    public float UnarmedTargetArc = 75f;

    /// <summary>Last unarmed choice (tests, debug): distance to the opponent (or -1) and whether it kicked.</summary>
    public (float Distance, bool Kick) LastUnarmedChoice { get; private set; } = (-1f, false);

    private readonly QueryDescription _opponents = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    /// <summary>Where a character's body is: its pelvis while it lies in its ragdoll, else its root.</summary>
    public static Vector3D<double> BodyPosition(Entity o, in TransformComponent ot)
    {
        if (o.Has<RagdollComponent>() && o.Get<RagdollComponent>() is { HasRootBody: true } r && r.Mode is RagdollMode.Active or RagdollMode.Limp)
            return r.RootBodyPosition;
        return ot.Position;
    }

    /// <summary>A living opponent lying in its ragdoll (knocked down, out cold): only a kick reaches it.</summary>
    public static bool IsDown(Entity o) => SkeletonHierarchy.IsAlive(o) && Asswipe.Client.Systems.Combat.TargetAwarenessSystem.IsDown(o);

    /// <summary>Horizontal distance to the nearest living character in front (float.MaxValue when none).</summary>
    public float NearestOpponent(Entity e, out Entity target)
    {
        target = Entity.Null;
        float best = float.MaxValue;
        var t = e.Get<TransformComponent>();
        Vector3 up = Up(t), facing = Facing(t);
        float cosArc = MathF.Cos(UnarmedTargetArc * MathF.PI / 180f);
        Entity found = Entity.Null;
        Core.World.Query(in _opponents, (Entity o, ref TransformComponent ot) =>
        {
            if (o == e || o.Has<DeadComponent>()) return;
            if (o.Has<HitReactionComponent>() && o.Get<HitReactionComponent>().Dead) return;
            Vector3 to = (BodyPosition(o, ot) - t.Position).ToFloat();
            to -= up * Vector3.Dot(to, up);
            float d = to.Length();
            if (d < 1e-3f || d >= best || d > 4f) return;
            if (Vector3.Dot(to / d, facing) < cosArc) return;
            best = d;
            found = o;
        });
        target = found;
        return best;
    }

    /// <summary>
    /// Share of a move's recovery after which a press queued during it starts the next move. Before it the move plays out
    /// (the fist comes back), so mashing the button queues one follow-up instead of cutting every move short.
    /// </summary>
    public const float LinkPoint = 0.45f;

    private static void Enter(ref CombatActionComponent a, CombatActionState state, float length)
    {
        a.State = state;
        a.StateTime = 0f;
        a.StateLength = length;
    }

    private static void EndChain(ref CombatActionComponent a)
    {
        if (a.ComboIndex > 0 || a.State != CombatActionState.Idle) a.ChainCount = Math.Max(a.ChainCount, a.ComboIndex + 1);
        a.State = CombatActionState.Idle;
        a.ComboIndex = 0;
        a.HeavyAttack = false;
        a.ChainQueued = a.ThrowQueued = false;
    }

    /// <summary>The attack the action state is running (the pose graph node of the strike in play), or null.</summary>
    public static AttackDefinition? CurrentAttack(CombatWeaponPrototype? w, in CombatActionComponent a)
    {
        if (w == null) return null;
        w.ResolveGraph();
        return w.HasMoves ? w.Moves[Math.Clamp(a.ComboIndex, 0, w.Moves.Count - 1)] : null;
    }

    private static bool CanThrow(CombatWeaponPrototype? w) =>
        w != null && (w.Throwable || w.Kind is WeaponKind.Blade or WeaponKind.Blunt or WeaponKind.Throwable);

    private void StartThrow(ref CombatActionComponent a, bool chained)
    {
        a.ChainQueued = a.ThrowQueued = false;
        a.HeavyAttack = chained; // reused as "chained" for the release speed bonus
        Enter(ref a, CombatActionState.Throwing, chained ? ChainedThrowWindup : ThrowWindup);
    }

    private void StartSwap(ref CombatActionComponent a, ref HandsComponent l, in CombatActionIntent intent)
    {
        int target = intent.SwapTo ?? NextSlot(l, l.Current, intent.SwapStep);
        if (target >= l.Count) return;
        if (target == l.Current) return;
        var w = target >= 0 && l.IdAt(target) != null ? Proto.TryIndex<CombatWeaponPrototype>(l.IdAt(target)!) : null;
        a.SwapTarget = target;
        a.DrawAmount = 0f;
        Enter(ref a, CombatActionState.Swapping, w?.DrawTime ?? 0.15f);
    }

    private static int NextSlot(in HandsComponent l, int from, int step)
    {
        int n = l.Count;
        if (n == 0) return -1;
        int dir = step < 0 ? -1 : 1;
        int pos = from + 1; // cycle positions: 0 = unarmed, 1..n = slots
        for (int k = 1; k <= n + 1; k++)
        {
            int i = ((pos + dir * k) % (n + 1) + (n + 1)) % (n + 1) - 1;
            if (i < 0 || !l.ThrownAt(i)) return i;
        }
        return -1;
    }

    // =========================================================================================================
    // Melee
    // =========================================================================================================

    private static Vector3 Up(in TransformComponent t) => Vector3.Transform(Vector3.UnitY, t.Rotation);
    private static Vector3 Facing(in TransformComponent t) => Vector3.Transform(Vector3.UnitZ, t.Rotation);

    private static float HeightOf(AttackHeight h) => h switch { AttackHeight.High => 1.5f, AttackHeight.Low => 0.45f, _ => 1.1f };

    /// <summary>Where the last limb sweep's tip was (per attacker), so the next frame sweeps the arc between.</summary>
    private readonly Dictionary<Entity, Vector3D<double>> _lastTip = new();
    /// <summary>The striking fist's (or foot's) velocity this frame, from the arc its tip swept (per attacker, m/s).</summary>
    private readonly Dictionary<Entity, Vector3> _tipVelocity = new();
    private float _dt;

    // ---------------------------------------------------------------------------------------------------------
    // Unarmed blows: damage by closing speed
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Bare-handed blows hit by how fast the fist (or foot) closes on the limb it strikes: its own velocity (from the arc
    /// the sweep tip travelled) minus the struck collider's (DamageSystem.BoneVelocity), along the blow. Damage goes with
    /// the square of that speed (energy) against the attack's nominal speed (the weapon's swing speed x the attack's speed
    /// scale), between <see cref="UnarmedMinDamageScale"/> and <see cref="UnarmedMaxDamageScale"/>; the impulse goes with
    /// the speed. Off: the nominal speed, as before.
    /// </summary>
    public bool UnarmedVelocityDamage = true;
    public float UnarmedMinDamageScale = 0.1f;
    public float UnarmedMaxDamageScale = 2.5f;

    /// <summary>The last bare-handed blow (tests, debug): closing speed (m/s), nominal speed, and the damage scale it gave.</summary>
    public (float Closing, float Nominal, float Scale) LastUnarmedImpact { get; private set; }

    /// <summary>
    /// Closing speed (m/s) of the attacker's striking limb on <paramref name="hit"/>. On the active window's first frame
    /// the tip has no arc yet, so the fist counts as moving at <paramref name="nominal"/> along the facing.
    /// </summary>
    private float ClosingSpeed(Entity attacker, in CharacterRayHit hit, Vector3 facing, float nominal)
    {
        if (!_tipVelocity.TryGetValue(attacker, out var fist)) fist = facing * nominal;
        Vector3 rel = fist - _damage.BoneVelocity(hit.Target, hit.Bone);
        // Along the blow: into the surface it hit (a glancing brush counts for little).
        Vector3 into = hit.Normal.LengthSquared() > 1e-6f ? -Vector3.Normalize(hit.Normal) : facing;
        float along = Vector3.Dot(rel, into);
        // Colliders are rough shapes, so keep part of the full speed when the normal disagrees with the blow.
        return MathF.Max(along, rel.Length() * 0.35f);
    }

    /// <summary>
    /// The active window's hit test. An attack with animation overrides sweeps its striking limb: from the shoulder (or
    /// hip) out to the hand (or foot) plus the weapon's length past the hand, and along the arc the tip travelled since the
    /// last frame, with the limb placed where the strike pose has it at this point of the active window. An attack without
    /// overrides (or a rig without that limb) falls back to a straight cast in front of the chest at the attack's height.
    /// </summary>
    private void Sweep(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk)
    {
        var t = e.Get<TransformComponent>();
        Vector3 facing = Facing(t);

        // A strike pose: every limb it stores lands the blow.
        if (w.Kind == WeaponKind.Unarmed && SweepPoseStrike(e, ref a, w, atk, facing)) return;

        if ((atk.Upper != null || atk.Lower != null || atk.HasChain || atk.Pose.IsValid || atk.HasLegs)
            && (TryLiveLimb(e, Asswipe.Client.Systems.Animation.AttackAnimationSystem.RootBone(atk.Limb),
                    Asswipe.Client.Systems.Animation.AttackAnimationSystem.EffectorBone(atk.Limb), out var root, out var tip)
                || _attackAnim.TryStrikeLimb(e, atk, a, out root, out tip)))
        {
            Vector3 limb = (tip - root).ToFloat();
            float limbLength = limb.Length();
            Vector3 dir = limbLength > 1e-3f ? limb / limbLength : facing;
            var tipOut = tip + (dir * WeaponLength(w, atk.Limb)).ToDouble();
            float? bladeSweepRadius = null;
            bool drawnBlade = false;
            // A weapon in the hand strikes with the blade as it is drawn: from its grip to its tip (the sockets and placement of the
            // model), not a guess along the forearm. The arm behind it is not what hits.
            if (w.Kind != WeaponKind.Unarmed && atk.Limb is AttackLimb.HandL or AttackLimb.HandR
                && TryBladeSegment(e, out var bladeGrip, out var bladeTip, out float bladeRadius, out bool bladeLeft) && bladeLeft == LeftLimb(atk.Limb))
            {
                root = bladeGrip.ToDouble();
                tipOut = bladeTip.ToDouble();
                drawnBlade = true;
                // The sweep is as thick as the blade's own edge shape, not the default fist-sized capsule.
                if (Proto.TryIndex<WeaponDefinitionPrototype>(w.ID)?.HitShapes.Any(h => !h.IsPoint) == true) bladeSweepRadius = MathF.Max(0.06f, bladeRadius);
            }
            // Bare-handed, the blow is the fist (or foot) and the forearm (or shin) behind it, not the whole arm from the
            // shoulder: a bent arm up close does not count as having landed.
            if (w.Kind == WeaponKind.Unarmed) root = root + (tip - root) * 0.5;
            if (_lastTip.TryGetValue(e, out var prev) && _dt > 1e-4f)
            {
                _tipVelocity[e] = ((tipOut - prev) / _dt).ToFloat();
            }
            else _tipVelocity.Remove(e);
            // A weapon with hit shapes lands blows with those and only those: no makeshift grip-to-tip capsule beside them.
            if (drawnBlade && HitShapesOf(e).Count > 0)
            {
                _lastTip[e] = tipOut;
                SweepExtraShapes(e, ref a, w, atk, facing, skipMain: false);
                return;
            }
            bool hit = Cast(e, ref a, w, atk, root, tipOut, facing, bladeSweepRadius);
            // The backup sweep (last tip to this tip) is for fists and limbs; a drawn blade's own sweep already covers its length,
            // and a line across the whole arc of the swing is far bigger than the weapon.
            if (!hit && !drawnBlade && _lastTip.TryGetValue(e, out var last)) Cast(e, ref a, w, atk, last, tipOut, facing, bladeSweepRadius);
            _lastTip[e] = tipOut;
            // The weapon's other hitting parts (pommel, a second edge) sweep too, each at its own radius and damage type; the
            // main edge is the first capsule shape and was swept above.
            if (drawnBlade) SweepExtraShapes(e, ref a, w, atk, facing);
            return;
        }

        _tipVelocity.Remove(e);
        var origin = t.Position + (Up(t) * HeightOf(atk.Height) - facing * 0.1f).ToDouble();
        Cast(e, ref a, w, atk, origin, origin + (facing * (w.Reach + 0.1f)).ToDouble(), facing);
    }

    /// <summary>
    /// The sweep follows the limb where the rig really has it (the final pose of the last frame: the strike pose plus the
    /// look twist, the lean, the weapon's parry knock and the rest of what is layered on) instead of rebuilding the strike
    /// from the pose assets. Off: the rebuilt strike pose (a rig with no bones, or for comparing).
    /// </summary>
    public bool SweepFollowsBones = true;

    /// <summary>A limb's root joint and effector tip where the rig's bones are now (world), false when it has no such bones
    /// (or <see cref="SweepFollowsBones"/> is off) and the sweep falls back to the rebuilt pose.</summary>
    private bool TryLiveLimb(Entity rig, string rootName, string tipName, out Vector3D<double> root, out Vector3D<double> tip)
    {
        root = tip = default;
        if (!SweepFollowsBones || !SkeletonHierarchy.IsAlive(rig)) return false;
        var bones = SkeletonHierarchy.BoneMap(rig);
        if (!bones.TryGetValue(rootName, out var rootBone) || !bones.TryGetValue(tipName, out var tipBone)
            || !SkeletonHierarchy.IsAlive(rootBone) || !SkeletonHierarchy.IsAlive(tipBone)) return false;
        var rm = SkeletonHierarchy.ComputeWorldMatrix(rootBone);
        var tm = SkeletonHierarchy.ComputeWorldMatrix(tipBone);
        if (!SkeletonHierarchy.IsFinite(rm) || !SkeletonHierarchy.IsFinite(tm)) return false;
        root = rm.GetTranslation();
        tip = tm.GetTranslation();
        return true;
    }

    /// <summary>How far past the hand a weapon reaches (none for fists and kicks).</summary>
    public float WeaponLength(CombatWeaponPrototype w, AttackLimb limb) =>
        limb is AttackLimb.FootL or AttackLimb.FootR || w.Kind == WeaponKind.Unarmed ? 0.08f
        : MeleeLengthOf(w) is var len and > 0f ? len : MathF.Max(0.1f, w.Reach - 0.7f);

    /// <summary>How far the weapon's tip is past the hand (m), from its definition (its Edge socket or block rails); 0 for
    /// fists, claws, kicks and anything without a melee tip.</summary>
    public float MeleeLengthOf(CombatWeaponPrototype w) =>
        w.Kind == WeaponKind.Unarmed ? 0f : Proto.TryIndex<WeaponDefinitionPrototype>(w.ID)?.MeleeLength() ?? 0f;

    /// <summary>Arm length of <paramref name="e"/> (shoulder to hand, m), as measured from its rig; 0 when not measured.</summary>
    public static float ArmLengthOf(Entity e) =>
        e.Has<ActiveRagdollRigComponent>() ? e.Get<ActiveRagdollRigComponent>().ArmLength : 0f;

    /// <summary>
    /// How far <paramref name="e"/> can hit with <paramref name="w"/> (m from the shoulder): its arm length plus the
    /// weapon's length, plus <see cref="CombatRangeBuffer"/>. Fists and claws are just the arm. Falls back to the weapon's authored reach when the rig has no
    /// measured arm yet.
    /// </summary>
    public float CombatReach(Entity e, CombatWeaponPrototype w)
    {
        float arm = ArmLengthOf(e);
        return (arm > 0f ? arm + MeleeLengthOf(w) : w.Reach) + CombatRangeBuffer;
    }

    /// <summary>Five feet (m; the engine is in metres) added to every fighter's combat range on top of arm length (+ weapon
    /// length): the distance at which an attack is signalled to its target and a defender reads a blow. Tunable.</summary>
    public static float CombatRangeBuffer = 1.524f;

    /// <summary>How much farther than bare hands the weapon <paramref name="e"/> holds reaches (m).</summary>
    public float WeaponExtension(Entity e) => CurrentWeapon(e) is { } w ? MeleeLengthOf(w) : 0f;

    /// <summary>Arm length a rig counts as having before its arms are measured (m).</summary>
    public float DefaultArmLength = 0.65f;

    /// <summary>
    /// The maximum range of what <paramref name="e"/> holds (m): its arm length plus the weapon's length (fists and claws
    /// are the arm alone), without <see cref="CombatRangeBuffer"/>. The AI spaces itself at this distance.
    /// </summary>
    public float WeaponRange(Entity e)
    {
        float arm = ArmLengthOf(e);
        if (arm <= 0f) arm = DefaultArmLength;
        return arm + WeaponExtension(e);
    }

    /// <summary>Last limb sweep segments (tests, debug): from, to.</summary>
    public readonly List<(Vector3D<double> From, Vector3D<double> To)> LastSweeps = new();

    /// <summary>One limb sweep as cast: the segment, its radius, whether it struck anything, and when (<see cref="SweepClock"/>).</summary>
    public sealed class SweepRecord
    {
        public Vector3D<double> From, To;
        public float Radius, Time;
        public bool Hit;
    }

    /// <summary>Recent limb sweeps with their radius and outcome (debug overlay's <c>sweeps</c> layer, tests).</summary>
    public readonly List<SweepRecord> RecentSweeps = new();
    /// <summary>Seconds of combat time since start (stamps <see cref="SweepRecord.Time"/>).</summary>
    public float SweepClock;

    /// <summary>The weapon's sweep radius before any limb scaling: its own <see cref="CombatWeaponPrototype.SweepRadius"/> when
    /// set, else the engine default for armed or bare-handed blows.</summary>
    public float BaseSweepRadius(CombatWeaponPrototype w) =>
        w.SweepRadius > 0f ? w.SweepRadius : w.Kind != WeaponKind.Unarmed ? SweepRadius : UnarmedSweepRadius;

    private readonly Dictionary<(Entity, string), Vector3D<double>> _lastShapePos = new();

    /// <summary>The targets this frame's sweep touched (cleared before each sweep).</summary>
    private readonly HashSet<Entity> _touched = new();

    /// <summary>Drops from a swing's hit list everything the latest sweep did not touch, so a target can be hit again after the sweep leaves it.</summary>
    public static void ForgetUntouched<T>(List<T> hitThisSwing, HashSet<T> touched) => hitThisSwing.RemoveAll(t => !touched.Contains(t));

    private void SweepExtraShapes(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk, Vector3 facing, bool skipMain = true)
    {
        var shapes = HitShapesOf(e);
        bool mainSkipped = false;
        foreach (var sh in shapes)
        {
            bool capsule = (sh.B - sh.A).LengthSquared() > 1e-6f;
            if (skipMain && capsule && !mainSkipped) { mainSkipped = true; continue; }
            var tip = sh.B.ToDouble();
            var key = (e, sh.Name);
            if (capsule) Cast(e, ref a, w, atk, sh.A.ToDouble(), tip, facing, MathF.Max(0.03f, sh.Radius), sh.Damage);
            else if (_lastShapePos.TryGetValue(key, out var prev)) Cast(e, ref a, w, atk, prev, tip, facing, MathF.Max(0.03f, sh.Radius), sh.Damage);
            _lastShapePos[key] = tip;
        }
    }

    private bool Cast(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk, Vector3D<double> from, Vector3D<double> to, Vector3 facing, float? radiusOverride = null, DamageType? damageOverride = null)
    {
        Vector3 seg = (to - from).ToFloat();
        float length = seg.Length();
        if (LastSweeps.Count > 64) LastSweeps.RemoveAt(0);
        LastSweeps.Add((from, to));
        float baseRadius = BaseSweepRadius(w);
        float radius = w.Kind != WeaponKind.Unarmed ? baseRadius
            : atk.Limb is AttackLimb.FootL or AttackLimb.FootR ? baseRadius * 1.75f
            : atk.Limb is AttackLimb.KneeL or AttackLimb.KneeR or AttackLimb.ElbowL or AttackLimb.ElbowR ? baseRadius * 1.4f : baseRadius;
        if (radiusOverride is float ro) radius = ro;
        var record = new SweepRecord { From = from, To = to, Radius = radius, Time = SweepClock };
        if (RecentSweeps.Count > 64) RecentSweeps.RemoveAt(0);
        RecentSweeps.Add(record);
        if (length < 1e-3f) return false;
        bool bodyHit = _damage.Raycast(from, seg / length, length, out var hit, e, radius);
        // A guard's weapon is in the way before the body behind it: the blow meets the blade first.
        bool onBlade = TryBladeContact(e, from, to, radius, bodyHit ? hit.Distance : float.MaxValue, out var bladeHit);
        if (onBlade) { hit = bladeHit; bodyHit = true; }
        _bladeContact = onBlade;
        if (!bodyHit) return false;
        record.Hit = true;
        // Bare-handed, an opponent's arms only stop the blow when they guard: otherwise the fist goes past the hands held
        // up in the stance (they are in the way at any fighting distance) to the head or body behind them.
        // A counter thrown at a limb goes for the arm itself.
        if (!onBlade && w.Kind == WeaponKind.Unarmed && IsArm(hit.Bone) && !Guarding(hit.Target) && !(a.Countering && a.AimOverride != null)
            && !_damage.Raycast(from, seg / length, length, out hit, e, radius, IsBody)) return false;
        _touched.Add(hit.Target);
        a.HitThisSwing ??= new List<Entity>();
        if (a.HitThisSwing.Contains(hit.Target)) return true;
        a.HitThisSwing.Add(hit.Target);
        RecordContact(e, hit, to, facing);

        float massScale = a.HeavyAttack ? HeavyMassScale : 1f;
        // Strength puts more mass behind the blow, agility more speed into it (square roots: a superhuman hits hard, not
        // like a truck).
        massScale *= MathF.Sqrt(AttributesComponent.StrengthOf(e)) * MathF.Max(0f, w.StrikeMassScale);
        float speedScale = MathF.Sqrt(AttributesComponent.AgilityOf(e)) * MathF.Max(0.05f, NerveComponent.LimbSpeedScaleOf(e));
        var input = DamageInput.Melee(damageOverride ?? w.DamageType, w.MassKg * massScale, w.SwingSpeed * atk.SpeedScale * speedScale, WeaponZones.DamageOf(WeaponZones.StrikeZone(w, atk)) * atk.DamageScale * MathF.Max(0f, w.DamageMultiplier), w.Sharpness);
        input.Height = atk.Height;
        input.Wound = atk.Wound ?? w.Wound;
        if (_tipVelocity.TryGetValue(e, out var motion)) input.Motion = motion;
        input = input.WithDirection(facing);
        if (w.Kind == WeaponKind.Unarmed && w.DamageType is DamageType.Unarmed or DamageType.Blunt && UnarmedVelocityDamage)
        {
            // Claws and other natural weapons are weapons; fists and feet hit by how fast they meet the limb.
            float nominal = MathF.Max(0.5f, w.SwingSpeed * atk.SpeedScale);
            float closing = ClosingSpeed(e, hit, facing, nominal);
            float ratio = closing / nominal;
            float scale = Math.Clamp(ratio * ratio, UnarmedMinDamageScale, UnarmedMaxDamageScale);
            input.BaseDamage *= scale;
            input.VelocityMps = MathF.Max(0.5f, closing);
            LastUnarmedImpact = (closing, nominal, scale);
            // The impulse from the limb's real effective mass and the struck body's, not a fixed fist mass.
            if (PhysicalStrikes) ApplyContactImpulse(e, atk, hit, ref input, w);
        }
        // A blow that meets a guard is parried (or softly blocked) on its own: CombatActionSystem.Parry.
        if (TryParry(e, ref a, w, atk, hit, input, to)) return true;
        _damage.ApplyHit(hit, input, e);
        return true;
    }

    // =========================================================================================================
    // Throws and projectiles
    // =========================================================================================================

    private void Release(Entity e, ref CombatActionComponent a, ref HandsComponent l)
    {
        var w = CurrentWeapon(e);
        bool chained = a.HeavyAttack;
        EndChain(ref a);
        if (w == null) return;

        var t = e.Get<TransformComponent>();
        Vector3 facing = Facing(t), up = Up(t);
        float speed = w.ThrowSpeed * (chained ? ChainedThrowSpeedBonus : 1f);
        bool sharp = w.Sharpness >= 0.5f;
        var input = DamageInput.Melee(DamageType.Throwable, MathF.Max(0.05f, w.Kind == WeaponKind.Throwable ? w.MassKg : w.MassKg * 0.5f), speed, WeaponZones.DamageOf(WeaponZones.StrikeZone(w, null)) * MathF.Max(0f, w.DamageMultiplier), sharp ? MathF.Max(0.5f, w.Sharpness) : 0f);
        input.IsMelee = false;
        Projectiles.Add(new ThrownProjectile
        {
            Thrower = e,
            Weapon = w.ID,
            Position = t.Position + (up * 1.4f + facing * 0.4f).ToDouble(),
            Velocity = facing * speed + up * 1.2f,
            Input = input
        });

        // The hand is now empty (or one knife fewer).
        if (l.Current >= 0 && l.Current < l.Count && l.ItemAt(l.Current) != null)
        {
            l.SetAmmo(l.Current, l.AmmoAt(l.Current) - 1);
            if (l.AmmoAt(l.Current) <= 0)
            {
                l.SetThrown(l.Current, true);
                int next = NextSlot(l, l.Current, 1);
                a.SwapTarget = next;
                var nw = next >= 0 ? Proto.TryIndex<CombatWeaponPrototype>(l.IdAt(next) ?? string.Empty) : null;
                Enter(ref a, CombatActionState.Swapping, nw?.DrawTime ?? 0.15f);
            }
        }
        else if (l.Current < 0)
        {
            // Unarmed "throw" (a rock picked up, a punch thrown) does not empty anything.
        }
    }

    private void StepProjectiles(float dt)
    {
        if (Projectiles.Count == 0 || dt <= 0f) return;
        for (int i = Projectiles.Count - 1; i >= 0; i--)
        {
            var p = Projectiles[i];
            p.Age += dt;
            Vector3 up = SkeletonHierarchy.IsAlive(p.Thrower) && p.Thrower.Has<TransformComponent>() ? Up(p.Thrower.Get<TransformComponent>()) : Vector3.UnitY;
            p.Velocity -= up * (Gravity * dt);
            Vector3 step = p.Velocity * dt;
            float len = step.Length();
            if (len < 1e-5f) continue;
            Vector3 dir = step / len;

            bool done = false;
            if (_damage.Raycast(p.Position, dir, len, out var hit, p.Thrower, 0.06f))
            {
                var input = p.Input;
                input.VelocityMps = p.Velocity.Length();
                input = input.WithDirection(dir);
                p.Hit = _damage.ApplyHit(hit, input, p.Thrower);
                p.Position = hit.Point;
                done = true;
            }
            else if (_bepu.RaycastWorld(p.Position.ToFloat(), dir, len, out var world))
            {
                p.Position += (dir * world.Distance).ToDouble();
                done = true;
            }
            else p.Position += step.ToDouble();

            if (done || p.Age > 6f)
            {
                Projectiles.RemoveAt(i);
                Landed.Add(p);
                if (Landed.Count > 16) Landed.RemoveAt(0);
            }
        }
    }

    // =========================================================================================================
    // Ranged
    // =========================================================================================================

    private void FireRanged(Entity e, ref CombatActionComponent a, ref HandsComponent l, CombatWeaponPrototype w, float speedScale)
    {
        var ammo = w.Ammo.IsValid ? Proto.TryIndex<AmmoPrototype>(w.Ammo.Id!) : null;
        if (ammo == null || l.Current < 0 || l.AmmoAt(l.Current) <= 0) return;
        l.SetAmmo(l.Current, l.AmmoAt(l.Current) - 1);
        a.FireCooldown = w.FireInterval;
        var t = e.Get<TransformComponent>();
        Vector3 facing = Facing(t), up = Up(t);
        var origin = t.Position + (up * 1.4f + facing * 0.3f).ToDouble();
        _damage.Fire(origin, facing, ammo.ToInput(ammo.MuzzleVelocityMps * speedScale), e, 300f);
    }

    // =========================================================================================================
    // Parries, recoil and guard breaks
    // =========================================================================================================

    [Event]
    public void OnHitDefended(ref HitDefendedEvent ev)
    {
        // Melee parries are settled in TryParry (the weapon is knocked off its line; nobody is staggered).
        if (_sendingParryEvent) return;
        switch (ev.Outcome)
        {
            case DefenseOutcome.Parried:
                Stagger(ev.Attacker, 1f, ev.Force);
                BlockedBy(ev.Attacker, ev.Target, ev.Bone, 0f);
                break;
            case DefenseOutcome.GuardBroken:
                Stagger(ev.Target, 1f, 0f);
                break;
            case DefenseOutcome.Blocked:
                // A weapon or shield took it on the guard: the attacker can't strike again straight away, and the
                // defender can answer with the free hand.
                BlockedBy(ev.Attacker, ev.Target, ev.Bone, 0f);
                break;
            case DefenseOutcome.None when ev.Force > 0f:
                Stagger(ev.Attacker, 0.5f, ev.Force); // blade bounced off hard armor
                break;
        }
    }

    /// <summary>Knocks a character off balance: actions stop for its stagger time and the weapon arm recoils.</summary>
    public void Stagger(Entity e, float scale, float recoilImpulse)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<CombatActionComponent>()) return;
        ref var a = ref e.Get<CombatActionComponent>();
        a.Blocking = false;
        a.GuardRaise = 0f;
        a.ChainQueued = a.ThrowQueued = false;
        a.ComboIndex = 0;
        Enter(ref a, CombatActionState.Staggered, a.StaggerTime * scale);
        // Bare fists recoil in the animation (AttackAnimationSystem's crossfade out of the cut-off punch), not by throwing
        // the forearm into a partial ragdoll, which made the arms flail between keys.
        bool unarmed = e.Has<HandsComponent>() && e.Get<HandsComponent>().Current < 0;
        if (recoilImpulse > 0f && !unarmed && e.Has<TransformComponent>())
        {
            var t = e.Get<TransformComponent>();
            Vector3 back = -Facing(t);
            var point = t.Position + (Up(t) * 1.2f).ToDouble();
            _reactions.React(new CharacterHitEvent(e, "forearm.R", point, back, MathF.Max(recoilImpulse, 12f), 0f, HitFlags.Blocked));
        }
    }
}
