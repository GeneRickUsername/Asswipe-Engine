using System.Numerics;

namespace Asswipe.Shared.Components.Wormholes;

/// <summary>
/// Holds one mouth of a wormhole open (<c>- type: WormholePart</c>), as long as exactly one other part of the same
/// <see cref="Pair"/> does too. Fitted into a machine, it works while its net is on. Anywhere else it always does.
/// </summary>
[Asswipe.Shared.Network.NotReplicated]
public struct WormholePartComponent : IComponent
{
    public string Pair = string.Empty;
    /// <summary>The size of the mouth (m). The smaller of the two counts.</summary>
    public float Radius = 3f;
    /// <summary>How far it is through the throat, from one mouth to the other (m). The longer of the two counts. 0 for no throat, and raised
    /// mouths never have one.</summary>
    public float Throat = 4f;
    /// <summary>How high the middle of the mouth is over the floor (m). At 0 half a ball stands on it. Has to be the same for both, or the
    /// smaller one counts.</summary>
    public float Raise;
    /// <summary>The floor under the middle of the mouth, seen from what holds the part.</summary>
    public Vector3 Offset;

    public WormholePartComponent() { }
}
