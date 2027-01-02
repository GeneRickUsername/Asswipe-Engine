using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Hands;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The bind: weapons (or arms) that meet too slowly to bounce apart (<see cref="SurfacesMetEvent"/>, from the parry) stay in
/// contact (BindContactSystem) and are fought over. An opposed roll (<see cref="RollKind.Bind"/>) every
/// <see cref="BindComponent.RollInterval"/> moves control: strength, the arm's condition, leverage (contact near the grip is
/// strong), mass and the fighters' usual roll modifiers. Whoever gets all of it has beaten the other's weapon aside.
/// <list type="bullet">
/// <item><b>Push</b> (attack forward, or heavy): a roll now, with a bonus.</item>
/// <item><b>Wind</b> (attack left or right): won by enough, it goes round the guard and opens it; lost, it gives up control.</item>
/// <item><b>Disengage</b> (attack back): leaves freely unless the other has the control, then a lost roll costs the guard.</item>
/// <item><b>Strike</b> (attack): with a limb that is free (FreeLimbStrikeSystem). <b>Grab</b>: into a grapple (ClinchSystem).</item>
/// </list>
/// The loser is out of guard; the winner gets an opening. Only the bound arm is taken, so a bind goes on beside a grapple or
/// being out of guard.
/// </summary>
public sealed class BindSystem : EntitySystem
{
    [Dependency] private BindContactSystem _contact = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private RiposteSystem _riposte = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -67; // after movement and the clinch, before the combat step reads the press

    private static readonly QueryDescription Fighters = new QueryDescription().WithAll<BindComponent>();

    /// <summary>The binds going on (debug, tests).</summary>
    public readonly List<BindPair> Pairs = new();
    /// <summary>The last bind that ended: how, and who won (Null: nobody).</summary>
    public (Entity A, Entity B, BindEnd How, Entity Winner)? LastEnd { get; private set; }

    public static bool IsBound(Entity e) => SkeletonHierarchy.IsAlive(e) && e.Has<BindComponent>() && e.Get<BindComponent>().Bound;

    // ------------------------------------------------------------------ meeting

    [Event]
    public void OnSurfacesMet(Entity<BindComponent> attacker, ref SurfacesMetEvent ev)
    {
        if (ev.Bound) return;
        ref var a = ref attacker.Comp;
        // Binds require both fighters to commit (clashing mid-swing, pressing forward into a block, or counter-attacking).
        bool defenderCommitted = ev.Defender.Has<CombatActionComponent>() && ev.Defender.Get<CombatActionComponent>() is var da
            && (da.State is CombatActionState.Windup or CombatActionState.Active
                || da.Intent.Attack || da.Intent.Heavy
                || da.Intent.Direction == MoveDirection.Forward
                || (da.Intent.Block && da.Intent.Direction == MoveDirection.Forward));
        if (!defenderCommitted) return;
        bool armed = ev.AttackerArmed || ev.DefenderArmed;
        float limit = armed ? a.WeaponBounceSpeed * 1.45f : a.LimbBounceSpeed * 0.65f;
        if (ev.Separation >= limit) return;
        ev.Bound = TryBind(attacker.Owner, ev.AttackerLeft, ev.AttackerArmed, ev.Defender, ev.DefenderLeft, ev.DefenderArmed);
    }

    /// <summary>Binds the two where their weapons or arms are now. False when either can't be bound.</summary>
    public bool TryBind(Entity attacker, bool attackerLeft, bool attackerArmed, Entity defender, bool defenderLeft, bool defenderArmed)
    {
        if (!CanBind(attacker, attackerLeft) || !CanBind(defender, defenderLeft)) return false;
        ref var a = ref attacker.Get<BindComponent>();
        ref var d = ref defender.Get<BindComponent>();
        (a.Left, a.Armed, d.Left, d.Armed) = (attackerLeft, attackerArmed, defenderLeft, defenderArmed);
        var pair = new BindPair { A = attacker, B = defender, RollLeft = a.RollInterval };
        if (!_contact.Begin(pair)) return false;
        (a.Opponent, d.Opponent) = (defender, attacker);
        a.Control = d.Control = 0f;
        a.ActionLeft = d.ActionLeft = 0f;
        Pairs.Add(pair);
        var started = new BindStartedEvent(defender);
        EventBus.Raise(attacker, ref started);
        started = new BindStartedEvent(attacker);
        EventBus.Raise(defender, ref started);
        return true;
    }

    private static bool CanBind(Entity e, bool left) => CloseQuarters.Able(e) && e.Has<BindComponent>()
        && e.Get<BindComponent>() is { Bound: false, CooldownLeft: <= 0f } && CombatRules.LimbFree(e, left ? AttackLimb.HandL : AttackLimb.HandR);

    // ------------------------------------------------------------------ the contest

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        float dt = MathF.Min(deltaTime, 0.05f);
        for (int i = Pairs.Count - 1; i >= 0; i--) Step(Pairs[i], dt);
        Core.World.Query(in Fighters, (ref BindComponent b) =>
        {
            b.Weight = Math.Clamp(b.Weight + (b.Bound ? dt : -dt) / MathF.Max(1e-3f, b.BlendTime), 0f, 1f);
            b.CooldownLeft = MathF.Max(0f, b.CooldownLeft - dt);
            b.ActionLeft = MathF.Max(0f, b.ActionLeft - dt);
        });
    }

    private void Step(BindPair pair, float dt)
    {
        if (!Holds(pair.A) || !Holds(pair.B) || !_contact.Step(pair, dt)) { Part(pair, BindEnd.Slipped); return; }
        var cfg = pair.A.Get<BindComponent>();
        pair.Time += dt;
        if (pair.Time >= cfg.MaxTime) { Part(pair, BindEnd.TimedOut); return; }
        if (Act(pair, pair.A) || Act(pair, pair.B)) return;
        pair.RollLeft -= dt;
        if (pair.RollLeft > 0f) return;
        pair.RollLeft = cfg.RollInterval;
        Contest(pair, pair.A, 0);
    }

    private static bool Holds(Entity e) => CloseQuarters.Able(e) && e.Has<BindComponent>();

    /// <summary>What a fighter does in the bind this frame. True when that ended it.</summary>
    private bool Act(BindPair pair, Entity e)
    {
        ref var a = ref e.Get<CombatActionComponent>();
        bool heavy = a.Intent.Heavy;
        var way = a.Intent.Direction;
        if (!heavy && (!a.Intent.Attack || way == MoveDirection.Neutral)) return false; // a neutral press is a blow with a free limb
        a.Intent.Attack = a.Intent.Heavy = false;
        ref var bind = ref e.Get<BindComponent>();
        if (bind.ActionLeft > 0f) return false;
        bind.ActionLeft = bind.ActionTime;
        if (heavy || way == MoveDirection.Forward)
        {
            LimbConditionSystem.Spend(e, 0.045f);
            return Contest(pair, e, bind.PushBonus);
        }
        if (way != MoveDirection.Back)
        {
            LimbConditionSystem.Spend(e, 0.035f);
            return Wind(pair, e);
        }
        Disengage(pair, e);
        return true;
    }

    private bool Wind(BindPair pair, Entity e)
    {
        int margin = Roll(pair, e, 0);
        if (margin < e.Get<BindComponent>().WindMargin) return Shift(pair, e, Math.Min(margin, 0));
        Win(pair, e, BindEnd.Wound);
        return true;
    }

    private void Disengage(BindPair pair, Entity e)
    {
        var bind = e.Get<BindComponent>();
        bool clean = bind.Control >= -bind.FreeExitControl || Roll(pair, e, 0) > 0;
        End(pair, BindEnd.Disengaged, clean ? Entity.Null : pair.Other(e));
    }

    /// <summary>A roll for control. True when it settled the bind.</summary>
    private bool Contest(BindPair pair, Entity e, int bonus) => Shift(pair, e, Roll(pair, e, bonus));

    private bool Shift(BindPair pair, Entity e, int margin)
    {
        var other = pair.Other(e);
        ref var mine = ref e.Get<BindComponent>();
        mine.Control = Math.Clamp(mine.Control + margin * mine.ControlPerMargin, -1f, 1f);
        other.Get<BindComponent>().Control = -mine.Control;
        if (MathF.Abs(mine.Control) < 1f) return false;
        Win(pair, mine.Control > 0f ? e : other, BindEnd.Pushed);
        return true;
    }

    private int Roll(BindPair pair, Entity e, int bonus)
    {
        var other = pair.Other(e);
        return CloseQuarters.Contest(e, other, RollKind.Bind, Bonus(e, other) + bonus, Bonus(other, e));
    }

    /// <summary>What a fighter brings to the roll.</summary>
    private int Bonus(Entity e, Entity other)
    {
        var b = e.Get<BindComponent>();
        float arm = LimbConditionComponent.StrengthOf(e, b.Left ? Limb.ArmL : Limb.ArmR);
        float held = BindMath.Leverage(b.Fraction, b.LeverageRange) + BindMath.Weight(MassOf(e), MassOf(other), b.MassPerDoubling, b.MassMost)
            + (arm - 1f) * b.ArmConditionRange;
        int gripBonus = b.Armed && e.Has<CombatStyleComponent>() && e.Get<CombatStyleComponent>().GripStyle == WeaponGripStyle.HalfSword ? 2 : 0;
        return (int)MathF.Round(held) + gripBonus + AbilityContest.ModifierOf(e, Ability.Strength) + _weaponry.ModifiersOf(e).AttackRoll;
    }

    private float MassOf(Entity e) =>
        e.Get<BindComponent>().Armed && _weaponry.HeldWeapon(e) is { } w ? w.MassKg : CombatRules.MassOf(e) * ParrySystem.Config(e).FleshMassShare;

    // ------------------------------------------------------------------ parting

    private void Win(BindPair pair, Entity winner, BindEnd how)
    {
        var loser = pair.Other(winner);
        var (w, l) = (winner.Get<BindComponent>(), loser.Get<BindComponent>());
        End(pair, how, winner);
        // Winning a Wind (Winden) shifts the winner straight into a high offensive winding guard for the riposte.
        if (how == BindEnd.Wound && w.Armed && winner.Has<CombatStyleComponent>())
        {
            ref var style = ref winner.Get<CombatStyleComponent>();
            style.ActiveGuard = style.SwordStyle switch
            {
                SwordSchool.WesternLongsword => CombatGuardKind.Ochs,
                SwordSchool.EasternKenjutsu => CombatGuardKind.Jodan,
                _ => CombatGuardKind.Pflug,
            };
        }
        _riposte.Open(winner, w.Left, w.Armed, loser, l.Left, w.OpeningTime);
    }

    /// <summary>The two came apart by themselves: whoever was being controlled comes out of it open.</summary>
    private void Part(BindPair pair, BindEnd how)
    {
        Entity winner = Entity.Null;
        if (Holds(pair.A) && Holds(pair.B) && pair.A.Get<BindComponent>() is var a && MathF.Abs(a.Control) > a.FreeExitControl)
            winner = a.Control > 0f ? pair.A : pair.B;
        End(pair, how, winner);
    }

    private void End(BindPair pair, BindEnd how, Entity winner)
    {
        Pairs.Remove(pair);
        LastEnd = (pair.A, pair.B, how, winner);
        Clear(pair.A);
        Clear(pair.B);
        if (winner != Entity.Null)
        {
            var lost = new OutOfGuardEvent(OutOfGuardCause.BindLost, winner);
            EventBus.Raise(pair.Other(winner), ref lost);
        }
        var ended = new BindEndedEvent(pair.B, winner, how);
        EventBus.Raise(pair.A, ref ended);
        ended = new BindEndedEvent(pair.A, winner, how);
        EventBus.Raise(pair.B, ref ended);
    }

    private static void Clear(Entity e)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<BindComponent>()) return;
        ref var b = ref e.Get<BindComponent>();
        b.Opponent = Entity.Null;
        b.Control = 0f;
        b.CooldownLeft = b.Cooldown;
    }

    // ------------------------------------------------------------------ what a bind asks of the rest

    /// <summary>The bound arm is taken, and with a weapon every hand on it.</summary>
    [Event]
    public void OnLimbCheck(Entity<BindComponent> fighter, ref LimbCheckEvent ev)
    {
        ref readonly var b = ref fighter.Comp;
        if (ev.Cancelled || !b.Bound) return;
        ev.Cancelled = CombatRules.ArmLimb(ev.Limb, b.Left);
        if (ev.Cancelled || !b.Armed) return;
        var weapon = new WeaponView(fighter.Owner).Held;
        foreach (var hand in HandsSystem.All(fighter.Owner))
            if (weapon != Entity.Null && HandsSystem.Held(hand) == weapon && CombatRules.ArmLimb(ev.Limb, hand.Get<HandComponent>().Left)) ev.Cancelled = true;
    }

    [Event]
    public void OnGuardCheck(Entity<BindComponent> fighter, ref GuardCheckEvent ev)
    {
        if (fighter.Comp.Bound) ev.Cancelled = true;
    }
}
