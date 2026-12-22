using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// A weapon held in the off (left) hand is clumsier: the flat -2 handedness penalty to attack roll, defense roll and speed, applied as a
/// subscriber to <see cref="CombatModifierEvent"/> so the combat code never asks which hand it is.
/// </summary>
public sealed class HandednessSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 20;

    /// <summary>The flat penalty an off-hand weapon takes on attack, defense and speed.</summary>
    public const int OffHandPenalty = 2;

    [Event]
    public void OnCombatModifier(ref CombatModifierEvent ev)
    {
        if (!NaturalWeaponsComponent.WieldsLeft(ev.Target)) return;
        ev.AttackRoll -= OffHandPenalty;
        ev.DefenseRoll -= OffHandPenalty;
        ev.Speed -= OffHandPenalty;
    }
}
