using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Player;

namespace Asswipe.Shared.Movement;

/// <summary>
/// Whether a character is "locked" to its aim: aiming down sights, guarding, or in a swing or throw (wind-up, active,
/// recovery). Locked, over-the-shoulder movement keeps the body on the aim and backpedals or strafes; unlocked, the body
/// turns to the way it moves and the look lets go of the camera when it swings too far off that path.
/// </summary>
public static class CombatStance
{
    public static bool IsLocked(Entity e)
    {
        if (e.Has<AimComponent>() && e.Get<AimComponent>().Aiming) return true;
        if (e.Has<CombatActionComponent>())
        {
            var c = e.Get<CombatActionComponent>();
            if (c.Blocking) return true;
            if (c.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery or CombatActionState.Throwing) return true;
        }
        return false;
    }
}
