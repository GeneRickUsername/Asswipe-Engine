namespace Asswipe.Shared.Combat;

/// <summary>How a roll-off between an attack and a defense turned out.</summary>
public enum RollOutcome : byte
{
    /// <summary>The attack beat the defense.</summary>
    Hit,
    /// <summary>The attack beat the defense and penetrated while the defense did not: a crit (double attack speed).</summary>
    CriticalHit,
    /// <summary>The defense held (it wins ties).</summary>
    Defended,
    /// <summary>The defense held and penetrated while the attack did not: a critical defense (double block speed).</summary>
    CriticalDefense,
    /// <summary>The attacker rolled a 1 and beat the defender: a miss, and the attacker defends. No fumble.</summary>
    AttackMissed,
    /// <summary>The attacker rolled a 1 and tied or lost: a fumble. The attacker misses.</summary>
    AttackerFumble,
    /// <summary>The defender rolled a 1 and lost: a fumble, and the defender is hit.</summary>
    DefenderFumble,
    /// <summary>Both rolled a 1: nothing happens but weapons waved about.</summary>
    BothFumble,
}

