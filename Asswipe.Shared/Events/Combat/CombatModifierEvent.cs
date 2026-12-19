using Arch.Core;

namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// Asked of whoever cares before a fighter's combat numbers are used: each subscriber multiplies the scales it affects
/// (a weapon in the off hand, a wound, a spell). Every scale starts at 1. Broadcast; handlers filter on <see cref="Target"/>.
/// </summary>
public struct CombatModifierEvent
{
    public Entity Target;
    /// <summary>Scales the speed (and so the force) of the fighter's blows.</summary>
    public float Attack;
    /// <summary>Scales how fast the guard comes up and the auto-defence reacts.</summary>
    public float Defense;
    /// <summary>Scales how fast the fighter's moves and footwork run.</summary>
    public float Speed;

    public CombatModifierEvent(Entity target)
    {
        Target = target;
        Attack = Defense = Speed = 1f;
    }
}
