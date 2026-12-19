using System.Numerics;

namespace Asswipe.Shared.Components.Combat;

/// <summary>A place on a body another fighter can take hold of: a bone, and an offset in the character's frame
/// (X left, Y up, Z forward) from the bone's head.</summary>
public sealed class ClinchSocket
{
    public string Name = string.Empty;
    public string Bone = string.Empty;
    public Vector3 Offset;
}

