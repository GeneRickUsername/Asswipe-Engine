using System.Numerics;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>One limb of a bow: two bones that bend alike, and where the string is tied to the second.</summary>
public sealed class BowLimb
{
    public string Root = string.Empty;
    public string Outer = string.Empty;
    /// <summary>The string's end at rest, in the weapon's frame (m).</summary>
    public Vector3 Tip;
}
