using System.Numerics;

namespace Asswipe.Shared.Components.Combat;

/// <summary>A point on a character: a bone plus an offset in the rig's orientation.</summary>
public sealed class CharacterSocket
{
    public string Bone = string.Empty;
    public Vector3 Offset = Vector3.Zero;
}

