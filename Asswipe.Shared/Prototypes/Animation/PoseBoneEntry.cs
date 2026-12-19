using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Animation;

public sealed class PoseBoneEntry
{
    public string Bone = string.Empty;

    /// <summary>Local rotation. Quaternion [x, y, z, w] or Euler degrees [pitch, yaw, roll].</summary>
    public Quaternion? Rotation;

    /// <summary>Local position, in the parent bone's units. Omit to keep the rest position.</summary>
    public Vector3? Position;

    /// <summary>Local scale. Omit to keep the rest scale.</summary>
    public Vector3? Scale;

    /// <summary>Per-bone influence 0..1 (masks, partial poses).</summary>
    public float Weight = 1f;
}

