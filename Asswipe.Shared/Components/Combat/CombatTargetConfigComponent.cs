namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a fighter finds the opponent in front of it (authored in the entity prototype, <c>- type: CombatTargetConfig</c>):
/// the arc that still counts as in front, how far it looks, and how close a body on the floor turns any press into a kick
/// at it. The values written here are the fallbacks when a prototype leaves a field out; CombatTargetSystem and the move
/// pickers read everything from the component.
/// </summary>
public struct CombatTargetConfigComponent : IComponent
{
    /// <summary>How far round from the facing an opponent still counts as in front (degrees).</summary>
    public float UnarmedTargetArc = 75f;
    /// <summary>Horizontal distance (m) beyond which an opponent is ignored.</summary>
    public float ScanRange = 4f;
    /// <summary>A body lying this close (m) in front turns any press into a kick at it.</summary>
    public float DownKickRange = 2.4f;

    public CombatTargetConfigComponent() { }
}
