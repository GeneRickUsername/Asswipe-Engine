using System.Numerics;

namespace Asswipe.Shared.Components.AI;

/// <summary>Three-way combat factions: Blue (heavy-hitting), Red (fast belt-fed), Purple (exotic laser &amp; plasma).</summary>
public enum FactionId : int
{
    Neutral = 0,
    Blue = 1,
    Red = 2,
    Purple = 3
}

/// <summary>
/// Identifies a character's faction allegiance for three-way faction warfare and S.T.A.L.K.E.R.-style squad grouping.
/// Synced with <see cref="AiComponent.Team"/> so all three factions automatically engage each other.
/// </summary>
public struct FactionComponent : IComponent
{
    public FactionId Faction;

    public readonly Vector4 Color => Faction switch
    {
        FactionId.Blue => new Vector4(0.18f, 0.42f, 0.88f, 1f),
        FactionId.Red => new Vector4(0.86f, 0.18f, 0.16f, 1f),
        FactionId.Purple => new Vector4(0.64f, 0.22f, 0.86f, 1f),
        _ => new Vector4(0.55f, 0.55f, 0.55f, 1f),
    };
}
