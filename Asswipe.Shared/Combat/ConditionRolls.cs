using Arch.Core.Extensions;
using Asswipe.Engine;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Events.Roll;

namespace Asswipe.Shared.Combat;

/// <summary>
/// A body in a bad way defends with a lesser die and without the -6: a d12p in pain, a d10p helpless (dead, unconscious,
/// knocked down, too dazed to fight) or for something that was never alive. The d10p wins when both apply. In Shared so
/// client and server agree.
/// </summary>
public static class ConditionRolls
{
    [Event]
    public static void OnRoll(Entity roller, ref RollEvent ev)
    {
        if (ev.Kind != RollKind.Defense) return;
        if (Helpless(roller)) ev.Die = Die.D10;
        else if (roller.Has<NerveComponent>() && roller.Get<NerveComponent>().InPain) ev.Die = Die.D12;
        else return;
        ev.Modifier = 0;
    }

    public static bool Helpless(Entity e)
    {
        bool nerve = e.Has<NerveComponent>(), reaction = e.Has<HitReactionComponent>();
        if (!nerve && !reaction && !e.Has<CombatActionComponent>()) return true; // inanimate
        if (e.Has<DeadComponent>()) return true;
        if (reaction)
        {
            ref readonly var r = ref e.Get<HitReactionComponent>();
            if (r.Dead || r.Dying || r.KnockedDown) return true;
        }
        if (!nerve) return false;
        ref readonly var n = ref e.Get<NerveComponent>();
        return n.Unconscious || n.DazedOut;
    }
}
