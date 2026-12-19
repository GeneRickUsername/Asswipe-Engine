using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

public enum CombatActionState : byte
{
    Idle = 0,
    Windup,
    Active,
    Recovery,
    Throwing,
    Swapping,
    Reloading,
    Drawing,
    Staggered
}

