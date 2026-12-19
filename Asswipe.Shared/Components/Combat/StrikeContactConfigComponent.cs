namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a landed strike's contact point is found and used (authored in the entity prototype, <c>- type: StrikeContactConfig</c>
/// on the attacker): how far the limb drives past the point of contact, and the thin cast that finds the front of what was hit.
/// The values written here are the fallbacks when a prototype leaves a field out; StrikeContactSystem reads them from the component.
/// </summary>
public struct StrikeContactConfigComponent : IComponent
{
    /// <summary>How far past the point of contact a strike drives (m).</summary>
    public float FollowThroughDepth = 0.07f;
    /// <summary>The surface cast starts this far behind the tip (m), runs this far (m), and is this thick (m).</summary>
    public float CastBackoff = 0.5f, CastLength = 1.0f, CastRadius = 0.04f;

    public StrikeContactConfigComponent() { }
}
