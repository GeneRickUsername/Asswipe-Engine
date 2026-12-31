using Asswipe.Shared.Combat;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Being out of guard (<c>- type: GuardRecovery</c>; GuardRecoverySystem). The penalty does not stack: a fighter is out of guard
/// or it is not.
/// </summary>
[NotReplicated]
public struct GuardRecoveryComponent : IComponent
{
    /// <summary>Taken off the attack and defense rolls while out of guard.</summary>
    public int AttackPenalty = 1, DefensePenalty = 1;
    /// <summary>Seconds (at agility 1001) in a valid guard before the penalty goes.</summary>
    public float SettleTime = 0.35f;
    /// <summary>How far (m) a blocked blow must knock the guard aside to cost it.</summary>
    public float BlockDisplacement = 0.012f;

    [YamlIgnore] public bool Out;
    [YamlIgnore] public OutOfGuardCause Cause;
    [YamlIgnore] public float Settled;
    /// <summary>The strike that is out has met something.</summary>
    [YamlIgnore] public bool Connected;

    public GuardRecoveryComponent() { }
}
