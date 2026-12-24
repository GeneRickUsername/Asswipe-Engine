using System.Numerics;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>One ball of a clay body part.</summary>
public sealed class ClayBall
{
    public string Bone { get; set; } = string.Empty;
    /// <summary>Where it is (m), from the part's root.</summary>
    public Vector3 At { get; set; }
    public float Radius { get; set; } = 0.1f;
}
