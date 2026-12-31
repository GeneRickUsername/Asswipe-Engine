using System.Numerics;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Two fighters in a bind. Each one's side of it is its BindComponent.</summary>
public sealed class BindPair
{
    /// <summary>The one whose strike was met, and the one who met it.</summary>
    public Entity A, B;
    /// <summary>Square to both surfaces, from B's to A's.</summary>
    public Vector3 Normal;
    public float Time, RollLeft, ApartFor;
    /// <summary>The space between the surfaces last frame (m; under 0 they overlap).</summary>
    public float Gap;

    public Entity Other(Entity e) => e == A ? B : A;
}
