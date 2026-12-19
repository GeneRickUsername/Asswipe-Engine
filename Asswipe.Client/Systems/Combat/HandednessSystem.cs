using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// A weapon held in the off (left) hand is clumsier: the -2 handedness penalty to attack, defense and speed, applied as a
/// subscriber to <see cref="CombatModifierEvent"/> so the combat code never asks which hand it is.
/// </summary>
public sealed class HandednessSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 20;

    /// <summary>The scale an off-hand weapon runs at (attack, defense and speed alike). Tune here.</summary>
    public float OffHandScale = 0.9f;

    [Event]
    public void OnCombatModifier(ref CombatModifierEvent ev)
    {
        if (!HandsComponent.WieldsLeft(ev.Target)) return;
        ev.Attack *= OffHandScale;
        ev.Defense *= OffHandScale;
        ev.Speed *= OffHandScale;
    }
}
