using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Hold to strike. A press that came from a held button (<see cref="CombatActionIntent.HoldToStrike"/>) only goes through
/// while the button stays down: let go before the strike meets something or is fully out, and it is a feint, pulled back
/// from where it got to into the guard. Kept down, it is pressed again as each strike ends.
/// A press without the flag (AI, console) always goes through. Called from the combat step.
/// </summary>
public sealed class FeintSystem : EntitySystem
{
    [Dependency] private MeleeSweepSystem _sweep = default!;

    [Event]
    public void OnStrikeStarted(Entity<FeintComponent> fighter, ref StrikeStartedEvent ev) => fighter.Comp.Connected = false;

    [Event]
    public void OnStrikeConnected(Entity<FeintComponent> fighter, ref StrikeConnectedEvent ev) => fighter.Comp.Connected = true;

    /// <summary>
    /// A held button is pressed again and again: it links on through the strike's own pool, and starts afresh from the guard
    /// when there is nothing to link to. Not in a bind, where a press is a choice of what to do there.
    /// </summary>
    public static void Repeat(Entity e, in CombatActionComponent a, CombatWeaponPrototype? w, ref CombatActionIntent intent)
    {
        if (!intent.AttackHeld || intent.Block || a.State is not (CombatActionState.Idle or CombatActionState.Recovery) || w is not { IsPoseGraph: true } || BindSystem.IsBound(e)) return;
        intent.Attack = intent.HoldToStrike = true;
    }

    /// <summary>Follows the button: a queued press lapses when it is let go, and a strike on its way out is pulled back.</summary>
    public void Step(Entity e, ref CombatActionComponent a, CombatWeaponPrototype? w, in CombatActionIntent intent)
    {
        if (intent.Attack) a.HoldToStrike = intent.HoldToStrike;
        if (!a.HoldToStrike || intent.AttackHeld) return;
        a.ChainQueued = a.QueuedStart = false;
        if (w is not { IsPoseGraph: true } || !e.Has<FeintComponent>()) return;
        ref readonly var feint = ref e.Get<FeintComponent>();
        float progress = a.StateLength > 1e-4f ? a.StateTime / a.StateLength : 1f;
        bool windup = a.State == CombatActionState.Windup;
        if (!windup && (a.State != CombatActionState.Active || feint.Connected || progress >= feint.FeintUntil)) return;

        float reach = AttackAnimationSystem.PoseReach(a);
        // Pulled out of a chain, the body comes back from the last strike as well.
        bool fromGuard = CombatRules.Node(w, a.PoseFrom) is null or { Stage: PoseStage.Guard };
        CombatRules.Enter(ref a, CombatActionState.Recovery, MathF.Max(feint.MinReturnTime, feint.ReturnTime * (fromGuard ? reach : 1f)));
        a.Feinting = true;
        a.FeintReach = reach;
        a.StrikeRolled = false;
        if (windup) a.AimWeight = 0f; // nothing was aimed yet
        _sweep.ForgetTips(e);
        var ev = new FeintedEvent(a.StrikeTarget);
        EventBus.Raise(e, ref ev);
    }
}
