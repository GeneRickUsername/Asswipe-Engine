using Arch.Core;

namespace Asswipe.Shared.Events.Combat;

/// <summary>Which ability a contest is rolled on.</summary>
public enum Ability : byte { Strength, Agility }

/// <summary>
/// Asked before an opposed ability contest is rolled (strength against strength in a bind, agility against agility over a
/// stolen weapon): each subscriber adds its flat modifier (pain, a wound, a drug). Broadcast; handlers filter on <see cref="Target"/>.
/// </summary>
public struct AbilityModifierEvent
{
    public Entity Target;
    public Ability Ability;
    /// <summary>Added to the fighter's roll; starts at 0.</summary>
    public int Modifier;

    public AbilityModifierEvent(Entity target, Ability ability)
    {
        Target = target;
        Ability = ability;
        Modifier = 0;
    }
}
