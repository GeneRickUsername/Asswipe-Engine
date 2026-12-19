using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Animation;

/// <summary>
/// An IK target stored with a pose. <see cref="Target"/> is in metres relative to the rig root, in the root's rotation
/// frame but <em>not</em> its scale (the same convention as <c>ProceduralGaitLimbData.RestLocalOffset</c>), so it is
/// independent of the model's import units.
/// </summary>
public sealed class PoseEffectorEntry
{
    public string Bone = string.Empty;

    /// <summary>Top bone of the IK chain. Empty = <see cref="ParentHops"/> parents above <see cref="Bone"/>.</summary>
    public string SourceBone = string.Empty;

    public int ParentHops = 2;

    /// <summary>The source bone stays as posed; only the bones below it turn (see <c>FabrikChainSpec.HoldSource</c>).</summary>
    public bool HoldSource;

    public Vector3 Target;

    /// <summary>
    /// Optional target rotation of the effector bone, in the rig root's rotation frame (quaternion [x, y, z, w] or Euler
    /// degrees). Null = position only: the bone keeps its animated local rotation.
    /// </summary>
    public Quaternion? Rotation;

    /// <summary>
    /// Optional pole vector: a point, in the same rig frame as <see cref="Target"/>, the chain's middle joint (the elbow or
    /// knee: the joint just above the effector bone) bends toward. Null = the solver keeps the bend the pose gives it.
    /// </summary>
    public Vector3? Pole;
}

