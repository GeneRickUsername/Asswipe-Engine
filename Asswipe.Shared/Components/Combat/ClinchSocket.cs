using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Components.Combat;

/// <summary>A place on a body another fighter can take hold of: a bone, and an offset in the character's frame
/// (X left, Y up, Z forward) from the bone's head.</summary>
public sealed class ClinchSocket
{
    public string Name = string.Empty;
    public string Bone = string.Empty;
    public Vector3 Offset;
    /// <summary>The limbs that can't strike or block while this is held.</summary>
    public List<AttackLimb> Holds = new();
}
