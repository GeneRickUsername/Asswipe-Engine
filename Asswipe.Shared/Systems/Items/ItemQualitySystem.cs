using Asswipe.Shared.Components.Items;
using Asswipe.Shared.Data.Items;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Events.Tools;

namespace Asswipe.Shared.Systems.Items;

/// <summary>
/// What good and bad work is worth in a fight and at work. The weapon in hand counts for attack, defense, speed and damage.
/// Worn armor counts for defense only, as the average of its pieces.
/// </summary>
public sealed class ItemQualitySystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    [Event]
    public void OnCombatModifier(ref CombatModifierEvent ev)
    {
        var (weapon, armor) = ItemQuality.InFight(ev.Target);
        ev.AttackRoll += weapon;
        ev.DefenseRoll += weapon + armor;
        ev.Speed += weapon;
        ev.Damage += weapon;
    }

    [Event]
    public void OnToolRatings(Entity<ItemQualityComponent> ent, ref ToolRatingsEvent ev) => ev.Quality += ItemQuality.Of(ent.Owner);
}
