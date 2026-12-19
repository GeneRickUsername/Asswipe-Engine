using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Physics;

public enum ColliderShapeKind : byte
{
    /// <summary>Segment of <see cref="BoneColliderDefinition.Length"/> along the bone's +Y, swept by <see cref="BoneColliderDefinition.Radius"/>.</summary>
    Capsule = 0,
    Sphere = 1,
    /// <summary>Full extents in <see cref="BoneColliderDefinition.Size"/>.</summary>
    Box = 2,
    /// <summary>Radius x length along +Y.</summary>
    Cylinder = 3
}

