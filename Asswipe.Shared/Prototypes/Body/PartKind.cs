namespace Asswipe.Shared.Prototypes.Body;

/// <summary>What a body part can do for its creature.</summary>
public enum PartKind : byte
{
    Torso,
    Head,
    Arm,
    /// <summary>The creature stands and walks on it.</summary>
    Leg,
    Tail,
    Wing,
}
