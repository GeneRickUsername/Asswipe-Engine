using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Out of guard: a strike that met nothing, a parried strike, a block knocked aside, a broken guard, a lost bind or a missed
/// grab leaves the fighter open. It can still do everything, with <see cref="GuardRecoveryComponent"/>'s penalty on its attack
/// and defense rolls, until it has settled in a valid guard: between moves, weapon on line, and nothing cancelling
/// <see cref="GuardCheckEvent"/>. Any system puts a fighter out of guard by raising <see cref="OutOfGuardEvent"/> on it.
/// </summary>
public sealed class GuardRecoverySystem : EntitySystem
{
    /// <summary>Slowest a fighter settles, as a share of the usual speed.</summary>
    private const float MinSpeed = 0.1f;

    [Dependency] private WeaponDynamicsSystem _dynamics = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -64; // after the combat step

    private static readonly QueryDescription Fighters = new QueryDescription().WithAll<GuardRecoveryComponent, CombatActionComponent>();
    private readonly List<Entity> _out = new();

    public static bool IsOut(Entity e) => SkeletonHierarchy.IsAlive(e) && e.Has<GuardRecoveryComponent>() && e.Get<GuardRecoveryComponent>().Out;

    public override void Update(float deltaTime)
    {
        _out.Clear();
        Core.World.Query(in Fighters, (Entity e, ref GuardRecoveryComponent g) => { if (g.Out) _out.Add(e); });
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        foreach (var e in _out)
        {
            ref var g = ref e.Get<GuardRecoveryComponent>();
            if (!InGuard(e)) { g.Settled = 0f; continue; }
            g.Settled += dt * MathF.Max(MinSpeed, e.Get<CombatActionComponent>().Speed);
            if (g.Settled < g.SettleTime) continue;
            var back = new GuardRecoveredEvent(g.Cause);
            g.Out = false;
            g.Cause = OutOfGuardCause.None;
            EventBus.Raise(e, ref back);
        }
    }

    private bool InGuard(Entity e)
    {
        if (e.Get<CombatActionComponent>().State != CombatActionState.Idle || !_dynamics.OnLine(e) || !ActRules.CanAct(e)) return false;
        var check = new GuardCheckEvent();
        EventBus.Raise(e, ref check);
        return !check.Cancelled;
    }

    [Event]
    public void OnOutOfGuard(Entity<GuardRecoveryComponent> fighter, ref OutOfGuardEvent ev)
    {
        if (ev.Cancelled) return;
        ref var g = ref fighter.Comp;
        g.Out = true;
        g.Cause = ev.Cause;
        g.Settled = 0f;
    }

    [Event]
    public void OnModifiers(ref CombatModifierEvent ev)
    {
        if (!IsOut(ev.Target)) return;
        ref readonly var g = ref ev.Target.Get<GuardRecoveryComponent>();
        ev.AttackRoll -= g.AttackPenalty;
        ev.DefenseRoll -= g.DefensePenalty;
    }

    [Event]
    public void OnStrikeStarted(Entity<GuardRecoveryComponent> fighter, ref StrikeStartedEvent ev) => fighter.Comp.Connected = false;

    [Event]
    public void OnStrikeConnected(Entity<GuardRecoveryComponent> fighter, ref StrikeConnectedEvent ev) => fighter.Comp.Connected = true;

    [Event]
    public void OnStrikeFinished(Entity<GuardRecoveryComponent> fighter, ref StrikeFinishedEvent ev)
    {
        if (!fighter.Comp.Connected) Lose(fighter.Owner, OutOfGuardCause.MissedStrike, ev.Target);
    }

    [Event]
    public void OnHitDefended(ref HitDefendedEvent ev)
    {
        if (ev.Bound) return;
        switch (ev.Outcome)
        {
            // Only a blow: a shot that is stopped leaves the shooter's guard alone.
            case DefenseOutcome.Parried when SkeletonHierarchy.IsAlive(ev.Attacker) && ev.Attacker.Has<CombatActionComponent>()
                && ev.Attacker.Get<CombatActionComponent>().State is CombatActionState.Active or CombatActionState.Recovery or CombatActionState.Staggered:
                Lose(ev.Attacker, OutOfGuardCause.Parried, ev.Target);
                break;
            case DefenseOutcome.Blocked when SkeletonHierarchy.IsAlive(ev.Target) && ev.Target.Has<GuardRecoveryComponent>()
                && ev.Displacement >= ev.Target.Get<GuardRecoveryComponent>().BlockDisplacement:
                Lose(ev.Target, OutOfGuardCause.Displaced, ev.Attacker);
                break;
            case DefenseOutcome.GuardBroken:
                Lose(ev.Target, OutOfGuardCause.GuardBroken, ev.Attacker);
                break;
        }
    }

    private static void Lose(Entity e, OutOfGuardCause cause, Entity opponent)
    {
        var ev = new OutOfGuardEvent(cause, opponent);
        EventBus.Raise(e, ref ev);
    }
}
