namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// Asked of whoever cares before a fighter's combat numbers are used: each subscriber adds its flat modifier (a weapon in
/// the off hand, a wound, a spell). Broadcast; handlers filter on <see cref="Target"/>. Every modifier starts at 0.
/// </summary>
public struct CombatModifierEvent
{
    public Entity Target;
    /// <summary>Added to the fighter's attack roll.</summary>
    public int AttackRoll;
    /// <summary>Added to the fighter's defense roll.</summary>
    public int DefenseRoll;
    /// <summary>Flat speed: each point takes time off a pose transition (down to the transition's least time).</summary>
    public int Speed;
    /// <summary>Added to the damage of a blow with the weapon in hand, before armor.</summary>
    public int Damage;

    public CombatModifierEvent(Entity target)
    {
        Target = target;
        AttackRoll = DefenseRoll = Speed = Damage = 0;
    }
}
